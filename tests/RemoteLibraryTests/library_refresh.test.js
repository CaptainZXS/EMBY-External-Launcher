/* Code-level tests for Emby library refresh (official /Library/Refresh +
 * scheduled task progress, no invented progress/ETA, duplicate prevention,
 * network interruption handling, app sync and Settings UI wiring).
 * Run: node tests/RemoteLibraryTests/library_refresh.test.js */
'use strict';

const assert = require('assert');
const fs = require('fs');
const path = require('path');
const refresh = require('../../android/app/src/main/assets/www/library-refresh.js');

const ROOT = path.resolve(__dirname, '..', '..');
const read = (...parts) => fs.readFileSync(path.join(ROOT, ...parts), 'utf8');
const HTML = read('android', 'app', 'src', 'main', 'assets', 'www', 'index.html');
const APP_JS = read('android', 'app', 'src', 'main', 'assets', 'www', 'app.js');
const CSS = read('android', 'app', 'src', 'main', 'assets', 'www', 'styles.css');
const REFRESH_JS = read('android', 'app', 'src', 'main', 'assets', 'www', 'library-refresh.js');
const MAIN_ACTIVITY = read('android', 'app', 'src', 'main', 'java', 'com', 'mediaremote', 'app', 'MainActivity.kt');

let passed = 0;
const failures = [];
async function test(name, fn) {
    try {
        await fn();
        passed++;
        console.log('PASS  ' + name);
    } catch (error) {
        failures.push(name + ': ' + (error && error.stack || error));
        console.log('FAIL  ' + name + ' — ' + (error && error.message || error));
    }
}

const tick = (ms) => new Promise(resolve => setTimeout(resolve, ms || 0));
async function waitFor(condition, timeoutMs) {
    const deadline = Date.now() + (timeoutMs || 2000);
    while (Date.now() < deadline) {
        if (condition()) return true;
        await tick(5);
    }
    return condition();
}

function scanTask(state, options) {
    options = options || {};
    const task = {
        Name: 'Scan media library',
        State: state,
        Id: 'task-refresh-library',
        Key: 'RefreshLibrary',
        Description: 'Scans your media library to check for new and updated files.',
        Category: 'Library',
        IsHidden: false
    };
    if (options.percentage !== undefined) task.CurrentProgressPercentage = options.percentage;
    if (options.result !== undefined) task.LastExecutionResult = options.result;
    return task;
}

function taskResult(status, start, end, errorMessage) {
    const result = { Status: status, StartTimeUtc: start, EndTimeUtc: end };
    if (errorMessage) result.ErrorMessage = errorMessage;
    return result;
}

function previousCompletedTask() {
    return scanTask('Idle', {
        result: taskResult('Completed', '2026-12-20T10:00:00Z', '2026-12-20T10:00:20Z')
    });
}

(async () => {
    await test('Task parsing uses RefreshLibrary key/name and only accepts server-reported percentages', () => {
        const tasks = [
            { Key: 'RefreshGuide', Name: 'Refresh Guide', State: 'Running', CurrentProgressPercentage: 99 },
            scanTask('Running', { percentage: 42.5 })
        ];
        const task = refresh.findLibraryScanTask(tasks);
        assert.ok(task);
        assert.strictEqual(task.key, 'RefreshLibrary');
        assert.strictEqual(task.state, 'Running');
        assert.strictEqual(task.progressPercentage, 42.5);
        const byName = refresh.findLibraryScanTask([
            { Key: 'Other', Name: 'Scan media library', State: 'Running', CurrentProgressPercentage: 10 }
        ]);
        assert.strictEqual(byName.key, 'Other');
        assert.strictEqual(byName.progressPercentage, 10);
        assert.strictEqual(refresh.findLibraryScanTask(JSON.stringify(tasks)).key, 'RefreshLibrary');
        assert.strictEqual(refresh.findLibraryScanTask(null), null);
        assert.strictEqual(refresh.findLibraryScanTask([{ Key: 'RefreshGuide' }]), null);

        assert.strictEqual(refresh.normalizePercentage(0), 0);
        assert.strictEqual(refresh.normalizePercentage(100), 100);
        assert.strictEqual(refresh.normalizePercentage('37.5'), 37.5);
        assert.strictEqual(refresh.normalizePercentage('abc'), null);
        assert.strictEqual(refresh.normalizePercentage(null), null);
        assert.strictEqual(refresh.normalizePercentage(undefined), null);
        assert.strictEqual(refresh.normalizePercentage(-1), null);
        assert.strictEqual(refresh.normalizePercentage(101), null);
        assert.strictEqual(refresh.normalizePercentage(''), null);
    });

    await test('Progress snapshot uses real progress/ETA and never invents percentage when server omits it', () => {
        const running = scanTask('Running', { percentage: 25 });
        let snap = refresh.computeSnapshot({
            phase: 'running', running: true, task: running, startedAtMs: 1000, finishedAtMs: 0
        }, 11000);
        assert.strictEqual(snap.percentage, 25);
        assert.strictEqual(snap.percentText, '25%');
        assert.strictEqual(snap.remainingMs, 30000, '10s elapsed at 25% -> 30s estimated remaining');
        assert.ok(snap.etaText.includes('Est. remaining') && snap.etaText.includes('30s'));
        assert.strictEqual(snap.elapsedMs, 10000);
        assert.ok(snap.elapsedText.includes('10s'));
        assert.strictEqual(snap.indeterminate, false);
        assert.deepStrictEqual(snap.stageStates.map(s => [s.id, s.state]), [
            ['scanning', 'active'], ['metadata', 'active'], ['artwork', 'active'], ['synchronizing', 'pending']
        ]);

        const noPercentage = scanTask('Running');
        snap = refresh.computeSnapshot({
            phase: 'running', running: true, task: noPercentage, startedAtMs: 1000, finishedAtMs: 0
        }, 11000);
        assert.strictEqual(snap.percentage, null, 'missing server percentage stays null');
        assert.strictEqual(snap.percentText, '');
        assert.strictEqual(snap.remainingMs, null, 'no ETA is invented without server percentage');
        assert.ok(snap.etaText.includes('unavailable'));
        assert.strictEqual(snap.indeterminate, true);
        assert.ok(snap.statusText.includes('has not reported a progress percentage'));

        snap = refresh.computeSnapshot({ phase: 'running', running: true, task: scanTask('Running', { percentage: 0 }), startedAtMs: 1000 }, 5000);
        assert.strictEqual(snap.percentage, 0);
        assert.strictEqual(snap.remainingMs, null);
        assert.strictEqual(refresh.computeRemainingMs(50, 10000), 10000);
        assert.strictEqual(refresh.computeRemainingMs(100, 10000), 0);
        assert.strictEqual(refresh.computeRemainingMs(0, 10000), null);
        assert.strictEqual(refresh.computeRemainingMs(null, 10000), null);
    });

    await test('Stages reflect server scan, app synchronization, success and failure honestly', () => {
        let snap = refresh.computeSnapshot({ phase: 'requesting', running: true, startedAtMs: 1000 }, 1200);
        assert.deepStrictEqual(snap.stageStates.map(s => s.state), ['active', 'pending', 'pending', 'pending']);
        snap = refresh.computeSnapshot({ phase: 'waiting', running: true, startedAtMs: 1000 }, 1200);
        assert.deepStrictEqual(snap.stageStates.map(s => s.state), ['active', 'pending', 'pending', 'pending']);
        snap = refresh.computeSnapshot({ phase: 'syncing', running: true, task: scanTask('Idle', { result: taskResult('Completed', 'a', 'b') }), startedAtMs: 1000 }, 1200);
        assert.deepStrictEqual(snap.stageStates.map(s => s.state), ['done', 'done', 'done', 'active']);
        assert.ok(snap.statusText.includes('synchronizing'));
        snap = refresh.computeSnapshot({ phase: 'success', running: false, startedAtMs: 1000, finishedAtMs: 5000, message: 'Done' }, 6000);
        assert.deepStrictEqual(snap.stageStates.map(s => s.state), ['done', 'done', 'done', 'done']);
        assert.strictEqual(snap.message, 'Done');
        snap = refresh.computeSnapshot({ phase: 'failed', running: false, startedAtMs: 1000, finishedAtMs: 5000, failedStage: 'synchronizing', message: 'Sync failed' }, 6000);
        assert.deepStrictEqual(snap.stageStates.map(s => s.state), ['done', 'done', 'done', 'error']);
        snap = refresh.computeSnapshot({ phase: 'failed', running: false, startedAtMs: 1000, finishedAtMs: 5000, failedStage: 'scanning', message: 'Scan failed' }, 6000);
        assert.deepStrictEqual(snap.stageStates.map(s => s.state), ['error', 'pending', 'pending', 'pending']);
        assert.strictEqual(refresh.formatDuration(90000), '1m 30s');
        assert.strictEqual(refresh.formatDuration(3660000), '1h 01m');
    });

    await test('Controller triggers POST /Library/Refresh, polls real task progress, then syncs app and caches', async () => {
        const requests = [];
        const snapshots = [];
        const order = [];
        let getCount = 0;
        const ctrl = refresh.createLibraryRefreshController({
            request: async (method, path, body) => {
                requests.push({ method, path, body });
                if (method === 'GET' && path === '/ScheduledTasks') {
                    getCount++;
                    if (getCount === 1) return [previousCompletedTask()];
                    if (getCount === 2) return [scanTask('Running', { percentage: 25 })];
                    if (getCount === 3) return [scanTask('Running', { percentage: 75 })];
                    return [scanTask('Idle', {
                        result: taskResult('Completed', '2026-12-20T11:00:00Z', '2026-12-20T11:00:30Z')
                    })];
                }
                if (method === 'POST' && path === '/Library/Refresh') {
                    order.push('post');
                    return {};
                }
                throw new Error('unexpected ' + method + ' ' + path);
            },
            clearCaches: () => { order.push('clear-cache'); },
            onSyncApp: async () => { order.push('sync-app'); },
            onStateChange: s => snapshots.push(s),
            canStart: () => true,
            pollIntervalMs: 5, fastPollIntervalMs: 2
        });
        const started = await ctrl.start();
        assert.strictEqual(started.ok, true);
        assert.strictEqual(started.started, true);
        assert.deepStrictEqual(requests.slice(0, 2).map(r => r.method + ' ' + r.path), [
            'GET /ScheduledTasks', 'POST /Library/Refresh'
        ]);
        assert.deepStrictEqual(requests[1].body, {});
        await waitFor(() => !ctrl.getState().running, 1500);
        const final = ctrl.getState();
        assert.strictEqual(final.phase, 'success');
        assert.strictEqual(final.running, false);
        assert.ok(final.message.includes('synchronized'));
        assert.deepStrictEqual(final.stageStates.map(s => s.state), ['done', 'done', 'done', 'done']);
        assert.ok(snapshots.some(s => s.phase === 'running' && s.percentage === 25));
        assert.ok(snapshots.some(s => s.phase === 'running' && s.percentage === 75));
        assert.ok(snapshots.some(s => s.phase === 'syncing'));
        assert.strictEqual(requests.filter(r => r.method === 'POST').length, 1, 'single scan request');
        assert.deepStrictEqual(order, ['post', 'clear-cache', 'sync-app']);
        assert.strictEqual(snapshots[snapshots.length - 1].phase, 'success');
    });

    await test('Duplicate scan requests are prevented locally and by attaching to an already-running server task', async () => {
        let postCount = 0;
        let getCount = 0;
        const ctrl = refresh.createLibraryRefreshController({
            request: async (method, path) => {
                if (method === 'POST' && path === '/Library/Refresh') { postCount++; return {}; }
                if (method === 'GET' && path === '/ScheduledTasks') {
                    getCount++;
                    if (getCount === 1) return [previousCompletedTask()];
                    if (getCount === 2) return [scanTask('Running', { percentage: 10 })];
                    return [scanTask('Idle', { result: taskResult('Completed', '2026-12-20T12:00:00Z', '2026-12-20T12:00:10Z') })];
                }
                throw new Error('unexpected');
            },
            onSyncApp: async () => { },
            pollIntervalMs: 5, fastPollIntervalMs: 2
        });
        const first = ctrl.start();
        const second = await ctrl.start();
        assert.strictEqual(second.ok, false);
        assert.strictEqual(second.code, 'ALREADY_RUNNING');
        const firstResult = await first;
        assert.strictEqual(firstResult.ok, true);
        await waitFor(() => !ctrl.getState().running, 1000);
        assert.strictEqual(postCount, 1);

        // Server already running a scan started by another client: attach, no POST.
        let attachedPost = 0;
        let attachedGets = 0;
        const attached = refresh.createLibraryRefreshController({
            request: async (method, path) => {
                if (method === 'POST' && path === '/Library/Refresh') { attachedPost++; return {}; }
                if (method === 'GET' && path === '/ScheduledTasks') {
                    attachedGets++;
                    if (attachedGets === 1) {
                        return [scanTask('Running', {
                            percentage: 40,
                            result: taskResult('Completed', '2026-12-20T09:00:00Z', '2026-12-20T09:00:20Z')
                        })];
                    }
                    if (attachedGets === 2) return [scanTask('Running', { percentage: 80 })];
                    return [scanTask('Idle', { result: taskResult('Completed', '2026-12-20T13:00:00Z', '2026-12-20T13:00:20Z') })];
                }
                throw new Error('unexpected');
            },
            onSyncApp: async () => { },
            pollIntervalMs: 5, fastPollIntervalMs: 2
        });
        const attachStart = await attached.start();
        assert.strictEqual(attachStart.ok, true);
        assert.strictEqual(attachStart.attached, true);
        await waitFor(() => !attached.getState().running, 1000);
        assert.strictEqual(attached.getState().phase, 'success');
        assert.strictEqual(attachedPost, 0, 'must not send duplicate POST when server task is already running');
    });

    await test('Server permission, expired session and server-task failures produce clear failure messages', async () => {
        const forbidden = refresh.createLibraryRefreshController({
            request: async () => { throw { status: 403, code: 'FORBIDDEN', message: 'Forbidden' }; },
            onSyncApp: async () => { },
            pollIntervalMs: 5, fastPollIntervalMs: 2
        });
        const r1 = await forbidden.start();
        assert.strictEqual(r1.ok, false);
        assert.strictEqual(r1.code, 'FORBIDDEN');
        assert.ok(r1.message.toLowerCase().includes('administrator'));
        assert.strictEqual(forbidden.getState().phase, 'failed');
        assert.strictEqual(forbidden.getState().failedStage, 'scanning');

        const expired = refresh.createLibraryRefreshController({
            request: async () => { throw { status: 401, code: 'AUTH_EXPIRED', message: 'expired' }; },
            onSyncApp: async () => { }
        });
        const r2 = await expired.start();
        assert.strictEqual(r2.ok, false);
        assert.strictEqual(r2.code, 'AUTH_EXPIRED');
        assert.ok(r2.message.toLowerCase().includes('session expired'));

        let gets = 0;
        const failedTask = refresh.createLibraryRefreshController({
            request: async (method, path) => {
                if (method === 'POST') return {};
                gets++;
                if (gets === 1) return [previousCompletedTask()];
                return [scanTask('Idle', {
                    result: taskResult('Failed', '2026-12-20T14:00:00Z', '2026-12-20T14:00:10Z', 'Disk unavailable')
                })];
            },
            onSyncApp: async () => { },
            pollIntervalMs: 5, fastPollIntervalMs: 2
        });
        await failedTask.start();
        await waitFor(() => !failedTask.getState().running, 1000);
        assert.strictEqual(failedTask.getState().phase, 'failed');
        assert.ok(failedTask.getState().message.includes('failed'));
        assert.ok(failedTask.getState().message.includes('Disk unavailable'));
        assert.strictEqual(failedTask.getState().stageStates[0].state, 'error');
    });

    await test('Network interruptions during polling retry safely without duplicate POST and recover', async () => {
        let postCount = 0;
        let gets = 0;
        let syncCount = 0;
        const snapshots = [];
        const ctrl = refresh.createLibraryRefreshController({
            request: async (method, path) => {
                if (method === 'POST') { postCount++; return {}; }
                gets++;
                if (gets === 1) return [previousCompletedTask()];
                if (gets === 2) throw { status: 0, code: 'EMBY_UNAVAILABLE', message: 'offline' };
                if (gets === 3) return [scanTask('Running', { percentage: 50 })];
                return [scanTask('Idle', { result: taskResult('Completed', '2026-12-20T15:00:00Z', '2026-12-20T15:00:20Z') })];
            },
            onSyncApp: async () => { syncCount++; },
            onStateChange: s => snapshots.push(s),
            pollIntervalMs: 4, fastPollIntervalMs: 2, maxNetworkFailures: 3
        });
        await ctrl.start();
        await waitFor(() => !ctrl.getState().running, 1500);
        assert.strictEqual(ctrl.getState().phase, 'success');
        assert.strictEqual(postCount, 1, 'never re-POST after network interruption');
        assert.strictEqual(syncCount, 1);
        assert.ok(snapshots.some(s => s.interrupted === true && s.running === true));

        // Persistent loss eventually fails clearly and stops polling.
        let failGets = 0;
        let failPost = 0;
        const failing = refresh.createLibraryRefreshController({
            request: async (method) => {
                if (method === 'POST') { failPost++; return {}; }
                failGets++;
                if (failGets === 1) return [previousCompletedTask()];
                throw { status: 0, code: 'EMBY_UNAVAILABLE', message: 'offline' };
            },
            onSyncApp: async () => { },
            pollIntervalMs: 3, fastPollIntervalMs: 2, maxNetworkFailures: 2
        });
        await failing.start();
        await waitFor(() => !failing.getState().running, 1500);
        assert.strictEqual(failing.getState().phase, 'failed');
        assert.strictEqual(failing.getState().code, undefined);
        assert.ok(failing.getState().message.toLowerCase().includes('lost connection'));
        assert.strictEqual(failPost, 1);
    });

    await test('Fast server scan completion and app sync failure are both handled', async () => {
        let gets = 0;
        let syncs = 0;
        const fast = refresh.createLibraryRefreshController({
            request: async (method) => {
                if (method === 'POST') return {};
                gets++;
                if (gets === 1) return [previousCompletedTask()];
                return [scanTask('Idle', { result: taskResult('Completed', '2026-12-20T16:00:00Z', '2026-12-20T16:00:02Z') })];
            },
            onSyncApp: async () => { syncs++; },
            pollIntervalMs: 5, fastPollIntervalMs: 2
        });
        await fast.start();
        await waitFor(() => !fast.getState().running, 1000);
        assert.strictEqual(fast.getState().phase, 'success');
        assert.strictEqual(syncs, 1);

        let gets2 = 0;
        const syncFail = refresh.createLibraryRefreshController({
            request: async (method) => {
                if (method === 'POST') return {};
                gets2++;
                if (gets2 === 1) return [previousCompletedTask()];
                return [scanTask('Idle', { result: taskResult('Completed', '2026-12-20T16:10:00Z', '2026-12-20T16:10:02Z') })];
            },
            onSyncApp: async () => { throw new Error('library reload offline'); },
            pollIntervalMs: 5, fastPollIntervalMs: 2
        });
        await syncFail.start();
        await waitFor(() => !syncFail.getState().running, 1000);
        assert.strictEqual(syncFail.getState().phase, 'failed');
        assert.ok(syncFail.getState().message.includes('synchronizing the app library failed'));
        assert.strictEqual(syncFail.getState().stageStates[3].state, 'error');
        assert.deepStrictEqual(syncFail.getState().stageStates.slice(0, 3).map(s => s.state), ['done', 'done', 'done']);
    });

    await test('Settings UI exposes Refresh Emby Library button, progress/stages/status and app sync wiring', () => {
        assert.ok(HTML.includes('id="embyLibraryRefreshSection"'));
        assert.ok(HTML.includes('id="refreshEmbyLibraryBtn"') && HTML.includes('>Refresh Emby Library</button>'));
        for (const id of [
            'embyRefreshPanel', 'embyRefreshStatusText', 'embyRefreshPercent',
            'embyRefreshProgressTrack', 'embyRefreshProgressBar', 'embyRefreshElapsed',
            'embyRefreshEta', 'embyRefreshStages', 'embyRefreshMessage'
        ]) {
            assert.ok(HTML.includes('id="' + id + '"'), 'missing ' + id);
        }
        for (const stage of ['scanning', 'metadata', 'artwork', 'synchronizing']) {
            assert.ok(HTML.includes('data-stage="' + stage + '"'), 'missing stage ' + stage);
        }
        assert.ok(HTML.includes('Refreshing metadata') && HTML.includes('Updating artwork') &&
            HTML.includes('Synchronizing app library'));
        assert.ok(HTML.indexOf('library-refresh.js') >= 0 &&
            HTML.indexOf('library-refresh.js') < HTML.indexOf('app.js'));
        assert.strictEqual((HTML.match(/id="settingsSheet"/g) || []).length, 1, 'unique settings sheet id');
        assert.ok(HTML.includes('id="connectionSheet"'));
        for (const token of [
            'initializeEmbyLibraryRefresh', 'renderEmbyRefreshUi', 'syncAppAfterEmbyScan',
            'clearEmbyImageCache', 'libraryArtworkRevision', 'invalidateArtworkCaches', 'forceRefresh',
            'state.libraryRefresh.start()',
            'refreshEmbyLibraryBtn', 'embyRefreshProgressBar', 'embyRefreshStages'
        ]) {
            assert.ok(APP_JS.includes(token), 'app.js missing ' + token);
        }
        assert.ok(REFRESH_JS.includes("'/Library/Refresh'") && REFRESH_JS.includes("'/ScheduledTasks'") &&
            REFRESH_JS.includes("'RefreshLibrary'"), 'official Emby refresh/task endpoints wired');
        assert.ok(CSS.includes('.refresh-panel') && CSS.includes('.refresh-progress-fill') &&
            CSS.includes('.refresh-progress-track.is-indeterminate') && CSS.includes('.refresh-stages'));
        assert.ok(MAIN_ACTIVITY.includes('fun clearEmbyImageCache') && MAIN_ACTIVITY.includes('embyImageCache.evictAll()'));
    });

    console.log('');
    console.log(`RESULT: ${passed} passed, ${failures.length} failed`);
    if (failures.length) {
        for (const failure of failures) console.log('---\n' + failure);
    }
    process.exit(failures.length ? 1 : 0);
})();
