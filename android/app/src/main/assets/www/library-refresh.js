/* Media Remote — Emby library refresh controller.
 *
 * Triggers the official Emby Server library scan (POST /Library/Refresh),
 * monitors the real "Scan media library" scheduled task (Key RefreshLibrary)
 * through GET /ScheduledTasks, renders only server-reported percentage
 * progress and derives an estimated remaining time from that percentage and
 * elapsed time. Progress percentages and completion times are never invented.
 * On server completion it synchronizes the app's library, artwork and caches.
 */
(function (root) {
    'use strict';

    var TASK_KEY = 'RefreshLibrary';
    var TASK_NAME = /scan\s+media\s+library/i;
    var POLL_INTERVAL_MS = 800;
    var FAST_POLL_MS = 350;
    var MAX_NETWORK_FAILURES = 8;
    var MAX_WAIT_POLLS = 90;

    var STAGES = [
        { id: 'scanning', label: 'Scanning library' },
        { id: 'metadata', label: 'Refreshing metadata' },
        { id: 'artwork', label: 'Updating artwork & caches' },
        { id: 'synchronizing', label: 'Synchronizing app library' }
    ];

    function normalizePercentage(value) {
        if (value === null || value === undefined || value === '') return null;
        var number = Number(value);
        if (!isFinite(number) || number < 0 || number > 100) return null;
        return Math.round(number * 10) / 10;
    }

    function normalizeState(value) {
        var text = String(value == null ? '' : value).trim();
        if (!text) return '';
        return text.charAt(0).toUpperCase() + text.slice(1).toLowerCase();
    }

    function parseLastResult(raw) {
        if (!raw || typeof raw !== 'object') return null;
        var status = typeof raw.Status === 'string' ? raw.Status :
            (typeof raw.status === 'string' ? raw.status : '');
        var errorMessage = typeof raw.ErrorMessage === 'string' ? raw.ErrorMessage :
            (typeof raw.errorMessage === 'string' ? raw.errorMessage : '');
        var start = raw.StartTimeUtc || raw.startTimeUtc || '';
        var end = raw.EndTimeUtc || raw.endTimeUtc || '';
        return {
            status: status,
            errorMessage: errorMessage,
            startTimeUtc: String(start || ''),
            endTimeUtc: String(end || ''),
            signature: [status, String(start || ''), String(end || '')].join('|')
        };
    }

    function parseTaskInfo(raw) {
        if (!raw || typeof raw !== 'object') return null;
        var key = typeof raw.Key === 'string' ? raw.Key : (typeof raw.key === 'string' ? raw.key : '');
        var name = typeof raw.Name === 'string' ? raw.Name : (typeof raw.name === 'string' ? raw.name : '');
        var state = normalizeState(raw.State != null ? raw.State : raw.state);
        var percentage = normalizePercentage(raw.CurrentProgressPercentage != null
            ? raw.CurrentProgressPercentage : raw.currentProgressPercentage);
        var lastResult = parseLastResult(raw.LastExecutionResult || raw.lastExecutionResult);
        return {
            id: typeof raw.Id === 'string' ? raw.Id : (typeof raw.id === 'string' ? raw.id : ''),
            key: key,
            name: name,
            state: state,
            progressPercentage: percentage,
            lastResult: lastResult,
            lastResultSignature: lastResult ? lastResult.signature : '',
            description: typeof raw.Description === 'string' ? raw.Description : '',
            category: typeof raw.Category === 'string' ? raw.Category : ''
        };
    }

    function findLibraryScanTask(body) {
        var list = body;
        if (typeof body === 'string') {
            try { list = JSON.parse(body); } catch (e) { return null; }
        }
        if (list && !Array.isArray(list) && Array.isArray(list.Items)) list = list.Items;
        if (!Array.isArray(list)) return null;
        var parsed = [];
        for (var i = 0; i < list.length; i++) {
            var task = parseTaskInfo(list[i]);
            if (task) parsed.push(task);
        }
        var byKey = parsed.find(function (t) {
            return t.key && t.key.toLowerCase() === TASK_KEY.toLowerCase();
        });
        if (byKey) return byKey;
        var byName = parsed.find(function (t) { return TASK_NAME.test(t.name); });
        return byName || null;
    }

    function isRunningTask(task) {
        if (!task) return false;
        return task.state === 'Running' || task.state === 'Cancelling';
    }

    function computeRemainingMs(percentage, elapsedMs) {
        if (percentage === null || percentage === undefined) return null;
        var pct = Number(percentage);
        if (!isFinite(pct) || pct < 0 || pct > 100) return null;
        if (pct >= 100) return 0;
        if (pct <= 0) return null;
        if (!(elapsedMs > 0)) return null;
        return Math.max(0, Math.round(elapsedMs * (100 - pct) / pct));
    }

    function formatDuration(ms) {
        var totalSeconds = Math.max(0, Math.round(Number(ms) / 1000));
        var hours = Math.floor(totalSeconds / 3600);
        var minutes = Math.floor((totalSeconds % 3600) / 60);
        var seconds = totalSeconds % 60;
        if (hours > 0) return hours + 'h ' + (minutes < 10 ? '0' : '') + minutes + 'm';
        if (minutes > 0) return minutes + 'm ' + (seconds < 10 ? '0' : '') + seconds + 's';
        return seconds + 's';
    }

    function buildStages(phase, failedStage) {
        var scanningDone = phase === 'syncing' || phase === 'success';
        var serverRunning = phase === 'running';
        var syncActive = phase === 'syncing';
        return STAGES.map(function (stage) {
            var state = 'pending';
            if (phase === 'success') {
                state = 'done';
            } else if (phase === 'failed') {
                if (failedStage === stage.id) state = 'error';
                else if (stage.id === 'synchronizing' && failedStage === 'synchronizing') state = 'error';
                else if (stage.id === 'scanning' && failedStage !== 'scanning' && failedStage !== 'metadata' && failedStage !== 'artwork') state = 'done';
                else if (serverRunning || failedStage === 'synchronizing') state = 'done';
                else state = 'pending';
            } else if (phase === 'syncing') {
                state = stage.id === 'synchronizing' ? 'active' : 'done';
            } else if (phase === 'running') {
                state = (stage.id === 'scanning' || stage.id === 'metadata' || stage.id === 'artwork')
                    ? 'active' : 'pending';
            } else if (phase === 'waiting' || phase === 'requesting') {
                state = stage.id === 'scanning' ? 'active' : 'pending';
            }
            return { id: stage.id, label: stage.label, state: state };
        });
    }

    /**
     * Build the display snapshot from controller state. Only server-reported
     * CurrentProgressPercentage is used for the percentage/ETA; when the server
     * omits it, percentage and remainingMs stay null and the UI shows an
     * indeterminate bar without a numeric estimate.
     */
    function computeSnapshot(input, nowMs) {
        input = input || {};
        var phase = input.phase || 'idle';
        var task = input.task || null;
        if (task && task.progressPercentage === undefined && task.CurrentProgressPercentage !== undefined) {
            task = parseTaskInfo(task);
        }
        var running = input.running === true;
        var serverRunning = isRunningTask(task);
        var percentage = serverRunning ? normalizePercentage(task.progressPercentage) : null;
        var elapsedMs = 0;
        if (input.startedAtMs && (running || phase === 'success' || phase === 'failed')) {
            var end = phase === 'success' || phase === 'failed' ? (input.finishedAtMs || nowMs) : nowMs;
            elapsedMs = Math.max(0, Math.round(end - input.startedAtMs));
        }
        var remainingMs = (phase === 'running' || phase === 'interrupted')
            ? computeRemainingMs(percentage, elapsedMs) : null;
        var stages = buildStages(phase, input.failedStage || 'scanning');
        var statusText = '';
        var etaText = '';
        var percentText = percentage !== null ? (Math.round(percentage) + '%') : '';
        var message = input.message || '';
        if (input.interrupted && running) {
            statusText = 'Connection interrupted — retrying Emby server status…';
        } else if (phase === 'requesting') {
            statusText = 'Starting Emby library scan…';
        } else if (phase === 'waiting') {
            statusText = 'Waiting for the Emby server scan task to start…';
        } else if (phase === 'running') {
            statusText = (task && task.name ? task.name : 'Scan media library') +
                (task && task.state === 'Cancelling' ? ' — cancelling…' : ' is running…');
            if (percentage === null) {
                statusText += ' (server has not reported a progress percentage)';
            }
        } else if (phase === 'syncing') {
            statusText = 'Server scan complete — synchronizing app library, artwork and metadata…';
        } else if (phase === 'success') {
            statusText = message || 'Emby library refresh completed. App library, artwork and metadata synchronized.';
        } else if (phase === 'failed') {
            statusText = message || input.errorMessage || 'Emby library refresh failed.';
        } else {
            statusText = 'Ready to refresh the Emby library.';
        }
        if (phase === 'running' || phase === 'interrupted') {
            if (remainingMs !== null) etaText = 'Est. remaining ' + formatDuration(remainingMs);
            else if (percentage === null) etaText = 'Remaining time unavailable until server reports progress';
            else if (percentage <= 0) etaText = 'Remaining time unavailable at 0%';
        } else if (phase === 'syncing') {
            etaText = 'Finishing app synchronization';
        }
        var elapsedText = elapsedMs > 0 ? 'Elapsed ' + formatDuration(elapsedMs) : '';
        return {
            phase: phase,
            running: running,
            interrupted: input.interrupted === true,
            serverState: task ? task.state : '',
            taskName: task ? task.name : '',
            percentage: percentage,
            percentText: percentText,
            elapsedMs: elapsedMs,
            elapsedText: elapsedText,
            remainingMs: remainingMs,
            etaText: etaText,
            statusText: statusText,
            message: phase === 'success' || phase === 'failed' ? message || statusText : '',
            errorMessage: input.errorMessage || '',
            failedStage: input.failedStage || '',
            stageStates: stages,
            indeterminate: (phase === 'requesting' || phase === 'waiting' ||
                ((phase === 'running' || phase === 'interrupted') && percentage === null)) && phase !== 'failed' && phase !== 'success',
            networkFailures: input.networkFailures || 0,
            attached: input.attached === true,
            finishedAtMs: input.finishedAtMs || null
        };
    }

    function friendlyError(error) {
        var code = String(error && error.code || '');
        var status = Number(error && error.status) || 0;
        var message = error && typeof error.message === 'string' ? error.message : '';
        if (code === 'AUTH_EXPIRED' || code === 'AUTH_REQUIRED' || code === 'AUTH_FAILED') {
            return { code: code, message: 'Your Emby session expired. Sign in again to refresh the library.' };
        }
        if (status === 403 || code === 'FORBIDDEN' || code === 'FORBIDDEN_USER') {
            return { code: 'FORBIDDEN', message: 'Emby administrator permission is required to scan the library.' };
        }
        if (status === 429 || code === 'RATE_LIMITED') {
            return { code: 'RATE_LIMITED', message: 'Emby is busy. Wait a moment and try again.' };
        }
        if (code === 'EMBY_UNAVAILABLE' || status === 0 || code.indexOf('NETWORK') >= 0 || code === 'TIMEOUT') {
            return { code: code || 'EMBY_UNAVAILABLE', message: 'Could not reach the Emby server. Check the network connection and try again.' };
        }
        if (status >= 500) {
            return { code: 'HTTP_' + status, message: 'The Emby server reported an error while starting the library scan (HTTP ' + status + ').' };
        }
        return { code: code || 'SCAN_FAILED', message: message || 'Could not refresh the Emby library.' };
    }

    function createLibraryRefreshController(options) {
        options = options || {};
        var request = options.request;
        var onStateChange = typeof options.onStateChange === 'function' ? options.onStateChange : function () { };
        var onSyncApp = typeof options.onSyncApp === 'function' ? options.onSyncApp : function () { return Promise.resolve(); };
        var clearCaches = typeof options.clearCaches === 'function' ? options.clearCaches : function () { };
        var canStart = typeof options.canStart === 'function' ? options.canStart : function () { return true; };
        var now = typeof options.now === 'function' ? options.now : function () { return Date.now(); };
        var setTimer = options.setTimeout || function (fn, ms) { return setTimeout(fn, ms); };
        var clearTimer = options.clearTimeout || function (id) { return clearTimeout(id); };
        var pollIntervalMs = Number(options.pollIntervalMs) > 0 ? Number(options.pollIntervalMs) : POLL_INTERVAL_MS;
        var fastPollMs = Number(options.fastPollIntervalMs) > 0 ? Number(options.fastPollIntervalMs) : FAST_POLL_MS;
        var maxNetworkFailures = Number(options.maxNetworkFailures) > 0 ? Number(options.maxNetworkFailures) : MAX_NETWORK_FAILURES;
        var maxWaitPolls = Number(options.maxWaitPolls) > 0 ? Number(options.maxWaitPolls) : MAX_WAIT_POLLS;

        var state = {
            phase: 'idle',
            running: false,
            task: null,
            startedAtMs: 0,
            finishedAtMs: 0,
            baselineSignature: '',
            wasRunning: false,
            attached: false,
            triggerAccepted: false,
            networkFailures: 0,
            interrupted: false,
            waitPolls: 0,
            message: '',
            errorMessage: '',
            failedStage: 'scanning',
            generation: 0,
            pollTimer: null
        };

        function snapshot() {
            return computeSnapshot(state, now());
        }

        function emit() {
            var snap = snapshot();
            try { onStateChange(snap); } catch (e) { /* listener errors must not break scan */ }
            return snap;
        }

        function stopPolling() {
            if (state.pollTimer !== null) {
                try { clearTimer(state.pollTimer); } catch (e) { /* ignore */ }
                state.pollTimer = null;
            }
        }

        function finishFailure(gen, code, message, failedStage) {
            if (gen !== state.generation) return;
            stopPolling();
            state.running = false;
            state.phase = 'failed';
            state.finishedAtMs = now();
            state.interrupted = false;
            state.message = message;
            state.errorMessage = message;
            state.failedStage = failedStage || 'scanning';
            emit();
        }

        function schedulePoll(gen, delay) {
            stopPolling();
            if (gen !== state.generation || !state.running) return;
            var wait = Math.max(0, Number(delay) || pollIntervalMs);
            state.pollTimer = setTimer(function () {
                state.pollTimer = null;
                if (gen !== state.generation || !state.running) return;
                pollOnce(gen);
            }, wait);
        }

        async function completeServerScan(gen, task) {
            if (gen !== state.generation || !state.running) return;
            stopPolling();
            state.task = task;
            state.phase = 'syncing';
            state.interrupted = false;
            state.networkFailures = 0;
            state.message = '';
            state.errorMessage = '';
            emit();
            try {
                await Promise.resolve(clearCaches());
                await Promise.resolve(onSyncApp());
                if (gen !== state.generation) return;
                state.running = false;
                state.phase = 'success';
                state.finishedAtMs = now();
                state.failedStage = '';
                state.message = 'Emby library refresh completed. App library, artwork and metadata synchronized.';
                emit();
            } catch (error) {
                if (gen !== state.generation) return;
                finishFailure(gen, 'SYNC_FAILED',
                    'Emby server scan completed, but synchronizing the app library failed: ' +
                    ((error && error.message) || 'network error') + '.', 'synchronizing');
            }
        }

        async function pollOnce(gen) {
            if (gen !== state.generation || !state.running) return;
            var tasks;
            try {
                tasks = await request('GET', '/ScheduledTasks', null);
            } catch (error) {
                if (gen !== state.generation || !state.running) return;
                var friendly = friendlyError(error);
                if (friendly.code === 'AUTH_EXPIRED' || friendly.code === 'AUTH_REQUIRED' ||
                    friendly.code === 'AUTH_FAILED' || friendly.code === 'FORBIDDEN') {
                    finishFailure(gen, friendly.code, friendly.message, 'scanning');
                    return;
                }
                state.networkFailures++;
                state.interrupted = true;
                state.errorMessage = friendly.message;
                state.message = '';
                if (state.networkFailures > maxNetworkFailures) {
                    finishFailure(gen, 'NETWORK_INTERRUPTED',
                        'Lost connection to the Emby server during the scan. The server scan may still finish on its own; reconnect and refresh the library status.', 'scanning');
                    return;
                }
                emit();
                var backoff = Math.min(8000, pollIntervalMs * Math.pow(2, state.networkFailures - 1));
                schedulePoll(gen, backoff);
                return;
            }
            if (gen !== state.generation || !state.running) return;
            state.networkFailures = 0;
            state.interrupted = false;
            state.errorMessage = '';
            var task = findLibraryScanTask(tasks);
            if (!task) {
                state.waitPolls++;
                if (state.waitPolls > maxWaitPolls) {
                    finishFailure(gen, 'SCAN_TASK_MISSING',
                        'Emby did not report the library scan scheduled task. Check the Emby Dashboard.', 'scanning');
                    return;
                }
                state.phase = 'waiting';
                emit();
                schedulePoll(gen, pollIntervalMs);
                return;
            }
            state.task = task;
            if (isRunningTask(task)) {
                state.phase = 'running';
                state.wasRunning = true;
                state.waitPolls = 0;
                emit();
                schedulePoll(gen, pollIntervalMs);
                return;
            }
            var last = task.lastResult;
            var signature = task.lastResultSignature || '';
            var hasNewResult = !!(last && last.status && signature &&
                signature !== (state.baselineSignature || '') &&
                (state.triggerAccepted || state.attached || state.wasRunning));
            if (hasNewResult) {
                if (last.status.toLowerCase() === 'completed') {
                    await completeServerScan(gen, task);
                    return;
                }
                var reason = last.status.toLowerCase();
                var detail = last.errorMessage ? ': ' + last.errorMessage : '.';
                finishFailure(gen, 'EMBY_SCAN_' + last.status.toUpperCase(),
                    'Emby library scan ' + reason + detail, 'scanning');
                return;
            }
            // Scan was requested but the task has not entered Running yet (or a
            // fast scan has not produced its new LastExecutionResult yet).
            state.waitPolls++;
            if (state.waitPolls > maxWaitPolls) {
                finishFailure(gen, 'SCAN_NOT_STARTED',
                    'Emby accepted the refresh request but the scan task did not start. Check the Emby Dashboard.', 'scanning');
                return;
            }
            state.phase = state.wasRunning ? 'waiting' : 'waiting';
            emit();
            schedulePoll(gen, state.wasRunning ? pollIntervalMs : fastPollMs);
        }

        async function start() {
            if (state.running) {
                return {
                    ok: false, code: 'ALREADY_RUNNING',
                    message: 'A library scan is already in progress.', state: snapshot()
                };
            }
            if (typeof request !== 'function' || !canStart()) {
                var unavailable = snapshot();
                return {
                    ok: false, code: 'AUTH_REQUIRED',
                    message: 'Sign in to your Emby account to refresh the library.', state: unavailable
                };
            }
            stopPolling();
            state.generation++;
            var gen = state.generation;
            state.running = true;
            state.phase = 'requesting';
            state.task = null;
            state.startedAtMs = now();
            state.finishedAtMs = 0;
            state.baselineSignature = '';
            state.wasRunning = false;
            state.attached = false;
            state.triggerAccepted = false;
            state.networkFailures = 0;
            state.interrupted = false;
            state.waitPolls = 0;
            state.message = '';
            state.errorMessage = '';
            state.failedStage = '';
            emit();
            var preflightTask;
            try {
                // Check the server task first: if a scan is already running,
                // attach to it instead of sending a duplicate scan request.
                var tasks = await request('GET', '/ScheduledTasks', null);
                if (gen !== state.generation) return { ok: false, code: 'CANCELLED', state: snapshot() };
                preflightTask = findLibraryScanTask(tasks);
                if (preflightTask && isRunningTask(preflightTask)) {
                    state.task = preflightTask;
                    state.attached = true;
                    state.wasRunning = true;
                    state.baselineSignature = preflightTask.lastResultSignature || '';
                    state.phase = 'running';
                    state.startedAtMs = now();
                    emit();
                    schedulePoll(gen, pollIntervalMs);
                    return { ok: true, attached: true, state: snapshot() };
                }
                state.baselineSignature = preflightTask ? (preflightTask.lastResultSignature || '') : '';
                await request('POST', '/Library/Refresh', {});
                if (gen !== state.generation) return { ok: false, code: 'CANCELLED', state: snapshot() };
                state.triggerAccepted = true;
                state.phase = 'waiting';
                state.waitPolls = 0;
                emit();
                schedulePoll(gen, fastPollMs);
                return { ok: true, started: true, state: snapshot() };
            } catch (error) {
                if (gen !== state.generation) return { ok: false, code: 'CANCELLED', state: snapshot() };
                var friendly = friendlyError(error);
                finishFailure(gen, friendly.code, friendly.message, 'scanning');
                return { ok: false, code: friendly.code, message: friendly.message, state: snapshot() };
            }
        }

        function destroy() {
            stopPolling();
            state.generation++;
            state.running = false;
        }

        return {
            start: start,
            destroy: destroy,
            getState: snapshot
        };
    }

    var api = {
        TASK_KEY: TASK_KEY,
        STAGES: STAGES,
        POLL_INTERVAL_MS: POLL_INTERVAL_MS,
        normalizePercentage: normalizePercentage,
        parseTaskInfo: parseTaskInfo,
        findLibraryScanTask: findLibraryScanTask,
        isRunningTask: isRunningTask,
        computeRemainingMs: computeRemainingMs,
        formatDuration: formatDuration,
        buildStages: buildStages,
        computeSnapshot: computeSnapshot,
        createLibraryRefreshController: createLibraryRefreshController
    };

    if (typeof module !== 'undefined' && module.exports) module.exports = api;
    if (root) root.MediaRemoteLibraryRefresh = api;
})(typeof window !== 'undefined' ? window : (typeof globalThis !== 'undefined' ? globalThis : this));
