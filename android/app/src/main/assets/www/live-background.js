/* Media Remote — synchronized live video background + glass appearance logic.
 *
 * The desktop receiver exposes a low-resolution snapshot endpoint
 * (GET /api/live/frame) that captures frames from the real playback timeline.
 * This module decides when a background is allowed to display, polls frames
 * only while the app is foregrounded and video is actually playing, keeps the
 * background synchronized with play/pause/seek/media changes, backs off and
 * recovers gracefully from network failures, and persists the user's glass
 * opacity and enable/disable preference.
 */
(function (root) {
    'use strict';

    var STORAGE_ENABLED = 'mediaRemote.background.enabled';
    var STORAGE_OPACITY = 'mediaRemote.glass.opacity';
    var DEFAULT_ENABLED = true;
    var DEFAULT_OPACITY = 0.55;
    var MIN_OPACITY = 0.25;
    var MAX_OPACITY = 0.95;
    var FRAME_INTERVAL_MS = 500; // 2 fps low-resolution preview
    var FRAME_TIMEOUT_MS = 4000;
    var MAX_BACKOFF_MS = 8000;
    var MAX_FAILURES_BEFORE_CLEAR = 3;
    var SEEK_THRESHOLD_TICKS = 20000000; // 2 seconds
    var TICKS_PER_MS = 10000;
    var TERMINAL_CODES = { UNSUPPORTED: true, PREVIEW_UNSUPPORTED: true, AUDIO_ONLY: true, NO_PLAYBACK: true };

    function clamp(value, min, max) {
        value = Number(value);
        if (!isFinite(value)) return min;
        return Math.max(min, Math.min(max, value));
    }

    function normalizeOpacity(value, fallback) {
        if (value === null || value === undefined || value === '') {
            return typeof fallback === 'number' && isFinite(fallback)
                ? clamp(fallback, MIN_OPACITY, MAX_OPACITY)
                : DEFAULT_OPACITY;
        }
        var text = typeof value === 'string' ? value.trim() : '';
        var isPercent = text.indexOf('%') >= 0;
        var number = typeof value === 'string' ? Number(text.replace('%', '').trim()) : Number(value);
        if (!isFinite(number)) {
            return typeof fallback === 'number' && isFinite(fallback)
                ? clamp(fallback, MIN_OPACITY, MAX_OPACITY)
                : DEFAULT_OPACITY;
        }
        // Accept 0..1 fractions, 0..100 whole percentages and explicit '%'.
        if (isPercent || (number > 1 && number <= 100 && Math.abs(number - Math.round(number)) < 1e-9)) {
            number = number / 100;
        }
        return Math.round(clamp(number, MIN_OPACITY, MAX_OPACITY) * 100) / 100;
    }

    function normalizeEnabled(value, fallback) {
        if (value === null || value === undefined || value === '') {
            return fallback === undefined ? DEFAULT_ENABLED : fallback === true;
        }
        if (typeof value === 'boolean') return value;
        var text = String(value).trim().toLowerCase();
        if (text === 'false' || text === '0' || text === 'off' || text === 'no' || text === 'disabled') return false;
        if (text === 'true' || text === '1' || text === 'on' || text === 'yes' || text === 'enabled') return true;
        return fallback === undefined ? DEFAULT_ENABLED : fallback === true;
    }

    function readSettings(storage) {
        var enabled = DEFAULT_ENABLED;
        var opacity = DEFAULT_OPACITY;
        if (storage) {
            try {
                var rawEnabled = storage.getItem(STORAGE_ENABLED);
                enabled = normalizeEnabled(rawEnabled, DEFAULT_ENABLED);
                var rawOpacity = storage.getItem(STORAGE_OPACITY);
                opacity = normalizeOpacity(rawOpacity, DEFAULT_OPACITY);
            } catch (e) { /* storage unavailable */ }
        }
        return { enabled: enabled, opacity: opacity };
    }

    function saveEnabled(storage, enabled) {
        if (!storage) return;
        try { storage.setItem(STORAGE_ENABLED, enabled ? 'true' : 'false'); } catch (e) { /* ignore */ }
    }

    function saveOpacity(storage, opacity) {
        if (!storage) return;
        try { storage.setItem(STORAGE_OPACITY, String(normalizeOpacity(opacity))); } catch (e) { /* ignore */ }
    }

    /**
     * Decide whether the live background may display/stream for the current
     * app + receiver state. Pure and deterministic for tests.
     */
    function resolveSyncState(input) {
        input = input || {};
        var playback = input.playback || null;
        var base = {
            mode: 'idle',
            show: false,
            clear: true,
            reason: 'idle',
            message: '',
            itemId: playback && playback.itemId ? String(playback.itemId) : '',
            positionTicks: playback ? Number(playback.positionTicks) || 0 : 0,
            isPlaying: !!(playback && playback.isPlaying),
            isPaused: !!(playback && playback.isPaused),
            enabled: input.enabled !== false,
            opacity: normalizeOpacity(input.opacity, DEFAULT_OPACITY)
        };
        function out(patch) {
            var result = {};
            for (var key in base) if (Object.prototype.hasOwnProperty.call(base, key)) result[key] = base[key];
            if (patch) for (var k in patch) if (Object.prototype.hasOwnProperty.call(patch, k)) result[k] = patch[k];
            return result;
        }

        if (input.connectionLost || input.connected === false || input.authenticated === false) {
            return out({ reason: 'disconnected', message: 'Connection to the PC was lost.' });
        }
        if (!base.enabled) {
            return out({ reason: 'disabled', message: 'Live video background is turned off.' });
        }
        if (input.libraryOpen) {
            return out({ reason: 'library', message: 'Library artwork stays unaffected.' });
        }
        if (input.appVisible === false) {
            return out({ reason: 'hidden', message: 'Background paused while the app is hidden.' });
        }
        if (!playback || !playback.hasMedia) {
            return out({ reason: 'no-media', message: 'Nothing is playing on the PC.' });
        }
        if (playback.isAudio) {
            return out({ reason: 'audio', message: 'Audio playback has no video background.' });
        }
        var playbackState = String(playback.playbackState || '').toLowerCase();
        if (playbackState === 'stopped' || playbackState === 'idle' || playbackState === 'failed') {
            return out({ reason: 'stopped', message: 'Playback stopped on the PC.' });
        }
        var preview = playback.livePreview;
        if (preview && typeof preview === 'object') {
            if (preview.supported === false) {
                var code = String(preview.code || 'UNSUPPORTED');
                return out({
                    reason: code === 'PREVIEW_UNAVAILABLE' ? 'unavailable' : 'unsupported',
                    code: code,
                    message: preview.message || 'Live video background is not supported for this playback.'
                });
            }
            if (preview.available === false) {
                var previewCode = String(preview.code || 'PREVIEW_UNAVAILABLE');
                return out({
                    reason: previewCode === 'AUDIO_ONLY' ? 'audio' :
                        previewCode === 'NO_PLAYBACK' ? 'no-media' : 'unavailable',
                    code: previewCode,
                    message: preview.message || 'Live video preview is unavailable for the current playback.'
                });
            }
        }
        if (playback.isPaused) {
            return out({
                mode: 'hold', show: true, clear: false, reason: 'paused',
                message: 'Paused on the PC — background held at the paused frame.'
            });
        }
        if (playback.isPlaying) {
            return out({
                mode: 'stream', show: true, clear: false, reason: 'playing',
                message: 'Live video background active (2 fps low-resolution preview).'
            });
        }
        return out({ reason: 'stopped', message: 'Playback is not running.' });
    }

    function playbackSnapshot(playback, nowMs) {
        if (!playback) return null;
        return {
            itemId: playback.itemId ? String(playback.itemId) : '',
            positionTicks: Number(playback.positionTicks) || 0,
            isPlaying: playback.isPlaying === true,
            isPaused: playback.isPaused === true,
            hasMedia: playback.hasMedia === true,
            isAudio: playback.isAudio === true,
            at: Number(nowMs) || 0
        };
    }

    /**
     * Detect timeline transitions between the previous desktop playback sample
     * and the latest sample: play/pause/resume, seeks (position drift beyond
     * the threshold) and media changes.
     */
    function detectTransition(previous, next, nowMs) {
        var result = { mediaChanged: false, paused: false, resumed: false, seeked: false };
        if (!next) return result;
        if (!previous) return result; // first sample has no previous media to clear
        result.mediaChanged = previous.itemId !== (next.itemId || '');
        if (next.isPaused && !previous.isPaused) result.paused = true;
        result.resumed = next.isPlaying === true && !next.isPaused &&
            (previous.isPaused === true || previous.isPlaying !== true);
        if (!result.mediaChanged && previous.hasMedia && next.hasMedia) {
            var elapsed = Math.max(0, (Number(nowMs) || 0) - (Number(previous.at) || 0));
            var expected = Number(previous.positionTicks) || 0;
            if (previous.isPlaying && !previous.isPaused) expected += elapsed * TICKS_PER_MS;
            var actual = Number(next.positionTicks) || 0;
            if (Math.abs(actual - expected) > SEEK_THRESHOLD_TICKS) result.seeked = true;
        }
        return result;
    }

    function formatHostForUrl(host) {
        if (!host) return '';
        if (host.indexOf(':') !== -1 && host.charAt(0) !== '[') return '[' + host + ']';
        return host;
    }

    function headerValue(response, name) {
        try {
            if (response && response.headers) {
                if (typeof response.headers.get === 'function') {
                    var value = response.headers.get(name);
                    if (value !== null && value !== undefined) return String(value);
                }
                var lower = name.toLowerCase();
                if (response.headers[lower] !== undefined) return String(response.headers[lower]);
                for (var key in response.headers) {
                    if (Object.prototype.hasOwnProperty.call(response.headers, key) &&
                        key.toLowerCase() === lower && typeof response.headers[key] !== 'function') {
                        return String(response.headers[key]);
                    }
                }
            }
        } catch (e) { /* ignore */ }
        return '';
    }

    function createLiveBackgroundController(options) {
        options = options || {};
        var doc = options.document || (typeof document !== 'undefined' ? document : null);
        var win = options.window || (typeof window !== 'undefined' ? window : null);
        var storage = options.storage !== undefined ? options.storage : (function () {
            try { return win && win.localStorage ? win.localStorage : null; } catch (e) { return null; }
        })();
        var fetchImpl = options.fetch || (win && typeof win.fetch === 'function' ? win.fetch.bind(win) :
            (typeof fetch === 'function' ? fetch : null));
        var createObjectURL = options.createObjectURL || function (blob) {
            try {
                if (win && win.URL && typeof win.URL.createObjectURL === 'function') return win.URL.createObjectURL(blob);
            } catch (e) { /* ignore */ }
            return 'blob:preview-' + (++fallbackBlobId);
        };
        var revokeObjectURL = options.revokeObjectURL || function (url) {
            try {
                if (win && win.URL && typeof win.URL.revokeObjectURL === 'function') win.URL.revokeObjectURL(url);
            } catch (e) { /* ignore */ }
        };
        var now = typeof options.now === 'function' ? options.now : function () { return Date.now(); };
        var setTimer = options.setTimeout || function (fn, ms) { return setTimeout(fn, ms); };
        var clearTimer = options.clearTimeout || function (id) { return clearTimeout(id); };
        var frameIntervalMs = Number(options.frameIntervalMs) > 0 ? Number(options.frameIntervalMs) : FRAME_INTERVAL_MS;
        var frameTimeoutMs = Number(options.frameTimeoutMs) > 0 ? Number(options.frameTimeoutMs) : FRAME_TIMEOUT_MS;
        var maxBackoffMs = Number(options.maxBackoffMs) > 0 ? Number(options.maxBackoffMs) : MAX_BACKOFF_MS;
        var framesPerClear = Number(options.maxFailuresBeforeClear) > 0
            ? Number(options.maxFailuresBeforeClear) : MAX_FAILURES_BEFORE_CLEAR;
        var initial = readSettings(storage);
        var state = {
            enabled: options.enabled !== undefined ? normalizeEnabled(options.enabled, initial.enabled) : initial.enabled,
            opacity: options.opacity !== undefined ? normalizeOpacity(options.opacity, initial.opacity) : initial.opacity,
            disposed: false,
            sync: null,
            context: null,
            playbackPrev: null,
            frameUrl: '',
            frameMeta: null,
            activeItemId: '',
            inFlight: false,
            abortController: null,
            timeoutTimer: null,
            timer: null,
            reqSeq: 0,
            failureCount: 0,
            backoffMs: frameIntervalMs,
            lastError: null,
            statusKind: 'idle',
            statusMessage: 'Live video background is idle.',
            blockedKey: '',
            framesReceived: 0,
            lastFrameAt: 0
        };
        var fallbackBlobId = 0;

        function applyOpacity() {
            try {
                if (doc && doc.documentElement && doc.documentElement.style &&
                    typeof doc.documentElement.style.setProperty === 'function') {
                    doc.documentElement.style.setProperty('--glass-opacity', state.opacity.toFixed(2));
                    doc.documentElement.style.setProperty('--glass-opacity-percent', Math.round(state.opacity * 100) + '%');
                }
            } catch (e) { /* ignore */ }
        }

        function publicStatus() {
            var sync = state.sync || resolveSyncState({ enabled: state.enabled, opacity: state.opacity });
            return {
                enabled: state.enabled,
                opacity: state.opacity,
                mode: sync.mode,
                reason: sync.reason,
                show: !!sync.show && state.statusKind !== 'error-cleared' && state.statusKind !== 'unsupported',
                active: sync.show === true && sync.mode !== 'idle' && state.statusKind !== 'unsupported',
                streaming: sync.mode === 'stream' && !state.inFlight,
                statusKind: state.statusKind,
                message: state.statusMessage || sync.message || '',
                error: state.lastError,
                itemId: sync.itemId,
                positionTicks: sync.positionTicks,
                frameUrl: state.frameUrl,
                frameMeta: state.frameMeta,
                framesReceived: state.framesReceived,
                failureCount: state.failureCount
            };
        }

        function emitStatus() {
            var status = publicStatus();
            try { if (typeof options.onStatus === 'function') options.onStatus(status); } catch (e) { /* ignore */ }
            return status;
        }

        function stopTimer() {
            if (state.timer !== null) {
                clearTimer(state.timer);
                state.timer = null;
            }
        }

        function clearRequestTimeout() {
            if (state.timeoutTimer !== null) {
                clearTimer(state.timeoutTimer);
                state.timeoutTimer = null;
            }
        }

        function abortInFlight() {
            state.reqSeq++;
            if (state.abortController) {
                try { state.abortController.abort(); } catch (e) { /* ignore */ }
                state.abortController = null;
            }
            clearRequestTimeout();
            state.inFlight = false;
        }

        function revokeFrame() {
            var url = state.frameUrl;
            state.frameUrl = '';
            state.frameMeta = null;
            if (url) {
                try { revokeObjectURL(url); } catch (e) { /* ignore */ }
            }
        }

        function clearFrameAndAbort(notify) {
            stopTimer();
            abortInFlight();
            revokeFrame();
            state.failureCount = 0;
            state.backoffMs = frameIntervalMs;
            if (notify !== false) {
                try { if (typeof options.onClear === 'function') options.onClear(); } catch (e) { /* ignore */ }
            }
        }

        function scheduleNext(delay) {
            stopTimer();
            if (state.disposed) return;
            state.timer = setTimer(function () {
                state.timer = null;
                if (state.disposed) return;
                maybeFetch();
            }, Math.max(0, delay));
        }

        function readErrorBody(response) {
            try {
                if (response && typeof response.text === 'function') {
                    return Promise.resolve(response.text()).then(function (text) {
                        try {
                            var parsed = JSON.parse(text || '{}');
                            return {
                                code: typeof parsed.code === 'string' ? parsed.code : '',
                                message: typeof parsed.message === 'string' ? parsed.message : ''
                            };
                        } catch (e) { return { code: '', message: '' }; }
                    }, function () { return { code: '', message: '' }; });
                }
                if (response && typeof response.json === 'function') {
                    return Promise.resolve(response.json()).then(function (parsed) {
                        return {
                            code: parsed && typeof parsed.code === 'string' ? parsed.code : '',
                            message: parsed && typeof parsed.message === 'string' ? parsed.message : ''
                        };
                    }, function () { return { code: '', message: '' }; });
                }
            } catch (e) { /* ignore */ }
            return Promise.resolve({ code: '', message: '' });
        }

        function handleHttpError(seq, response, info, loop) {
            if (state.disposed || seq !== state.reqSeq) return;
            var status = Number(response && response.status) || 0;
            var code = info.code || (status === 401 ? 'AUTH_REQUIRED' : status === 429 ? 'RATE_LIMITED' : 'HTTP_' + status);
            var message = info.message || (status === 401 ? 'Sign in again to continue the live video background.' :
                status === 429 ? 'Live background is slowing down.' :
                status === 409 ? 'Playback is not available for the live background.' :
                status === 422 ? 'Live video background is not supported for this playback.' :
                'The live video background could not be loaded.');
            var terminal = TERMINAL_CODES[code] === true || status === 422 ||
                (status === 409 && (code === 'NO_PLAYBACK' || code === 'AUDIO_ONLY'));
            if (status === 401) {
                stopTimer();
                clearFrameAndAbort(true);
                state.statusKind = 'unauthorized';
                state.statusMessage = message;
                state.lastError = { code: code, status: status, message: message };
                emitStatus();
                return;
            }
            if (terminal) {
                stopTimer();
                clearFrameAndAbort(true);
                state.statusKind = 'unsupported';
                state.statusMessage = message;
                state.lastError = { code: code, status: status, message: message };
                var sync = state.sync;
                state.blockedKey = code + '|' + (sync && sync.itemId ? sync.itemId : '') + '|' +
                    (sync && sync.isPaused ? 'paused' : 'playing');
                emitStatus();
                return;
            }
            applyFailure(seq, { code: code, status: status, message: message }, loop);
        }

        function applyFailure(seq, error, loop) {
            if (state.disposed || seq !== state.reqSeq) return;
            state.inFlight = false;
            state.failureCount++;
            state.lastError = error;
            state.statusKind = 'error';
            state.statusMessage = error.message || 'Live video background connection failed.';
            if (state.failureCount >= framesPerClear && state.frameUrl) {
                revokeFrame();
                state.statusKind = 'error-cleared';
                try { if (typeof options.onClear === 'function') options.onClear(); } catch (e) { /* ignore */ }
            }
            emitStatus();
            if (!loop) return;
            var sync = state.sync;
            if (!sync || sync.mode !== 'stream') return;
            var exponent = Math.min(state.failureCount - 1, 5);
            state.backoffMs = Math.min(maxBackoffMs, Math.max(frameIntervalMs, frameIntervalMs * Math.pow(2, exponent)));
            scheduleNext(state.backoffMs);
        }

        function maybeFetch() {
            if (state.disposed) return;
            var sync = state.sync;
            if (!sync || !sync.show) return;
            if (state.blockedKey) return;
            var loop = sync.mode === 'stream';
            if (!loop && sync.mode !== 'hold') return;
            if (state.inFlight) return;
            var ctx = state.context;
            if (!ctx || !ctx.host || !fetchImpl) {
                state.statusKind = 'unavailable';
                state.statusMessage = 'Live video background requires a connected receiver.';
                emitStatus();
                return;
            }
            if (!loop && state.timer === null && state.inFlight) return;
            fetchFrame(loop);
        }

        function buildFrameUrl(ctx) {
            var port = Number(ctx.port) || 8765;
            return 'http://' + formatHostForUrl(ctx.host) + ':' + port + '/api/live/frame';
        }

        function fetchFrame(loop) {
            if (state.disposed || state.inFlight) return;
            var sync = state.sync;
            var ctx = state.context;
            if (!sync || !ctx || !ctx.host || !fetchImpl) return;
            var expectedItemId = sync.itemId || '';
            var url = buildFrameUrl(ctx);
            var headers = { 'Accept': 'image/jpeg,image/png,*/*' };
            if (ctx.token) headers['Authorization'] = 'Bearer ' + ctx.token;
            else if (ctx.pin) headers['X-Pairing-Pin'] = String(ctx.pin);
            var controller = null;
            try {
                if (typeof AbortController === 'function') controller = new AbortController();
            } catch (e) { controller = null; }
            var seq = ++state.reqSeq;
            state.inFlight = true;
            state.abortController = controller;
            state.statusKind = loop ? 'connecting' : 'holding';
            state.statusMessage = loop ? 'Loading live video background…' : 'Refreshing paused frame…';
            clearRequestTimeout();
            state.timeoutTimer = setTimer(function () {
                state.timeoutTimer = null;
                if (seq !== state.reqSeq || !state.inFlight) return;
                if (controller) { try { controller.abort(); } catch (e) { /* ignore */ } }
            }, frameTimeoutMs);

            var fetchOptions = { method: 'GET', headers: headers, cache: 'no-store', credentials: 'omit' };
            if (controller) fetchOptions.signal = controller.signal;
            var request;
            try {
                request = fetchImpl(url, fetchOptions);
            } catch (e) {
                request = Promise.reject(e);
            }
            Promise.resolve(request).then(function (response) {
                if (state.disposed || seq !== state.reqSeq) return;
                if (!response || !response.ok) {
                    return readErrorBody(response).then(function (info) {
                        clearRequestTimeout();
                        if (state.disposed || seq !== state.reqSeq) return;
                        state.inFlight = false;
                        state.abortController = null;
                        handleHttpError(seq, response || { status: 0 }, info, loop);
                    });
                }
                var contentType = headerValue(response, 'Content-Type').toLowerCase();
                if (contentType && contentType.indexOf('image/') !== 0) {
                    clearRequestTimeout();
                    state.inFlight = false;
                    state.abortController = null;
                    applyFailure(seq, {
                        code: 'BAD_RESPONSE',
                        message: 'The receiver did not return a live preview image.'
                    }, loop);
                    return;
                }
                var frameItemId = headerValue(response, 'X-Preview-Item-Id');
                if (frameItemId) {
                    try { frameItemId = decodeURIComponent(frameItemId); } catch (e) { /* keep raw */ }
                }
                if (expectedItemId && frameItemId && frameItemId !== expectedItemId) {
                    // A frame for the previous media arrived late: never show it.
                    clearRequestTimeout();
                    state.inFlight = false;
                    state.abortController = null;
                    if (state.sync && state.sync.mode === 'stream') scheduleNext(frameIntervalMs);
                    return;
                }
                var meta = {
                    frameId: headerValue(response, 'X-Preview-Frame-Id'),
                    itemId: frameItemId || expectedItemId,
                    positionTicks: Number(headerValue(response, 'X-Preview-Position-Ticks')) || 0,
                    width: Number(headerValue(response, 'X-Preview-Width')) || 0,
                    height: Number(headerValue(response, 'X-Preview-Height')) || 0,
                    source: headerValue(response, 'X-Preview-Source') || 'internal'
                };
                if (typeof response.blob === 'function') return response.blob().then(function (blob) { return { blob: blob, meta: meta }; });
                if (typeof response.arrayBuffer === 'function') {
                    return response.arrayBuffer().then(function (buf) { return { blob: buf, meta: meta }; });
                }
                return { blob: {}, meta: meta };
            }).then(function (result) {
                if (!result || state.disposed || seq !== state.reqSeq) return;
                clearRequestTimeout();
                if (!state.inFlight) return;
                if (state.sync && state.sync.itemId && result.meta.itemId &&
                    result.meta.itemId !== state.sync.itemId) {
                    state.inFlight = false;
                    state.abortController = null;
                    return;
                }
                var objectUrl = createObjectURL(result.blob);
                var oldUrl = state.frameUrl;
                state.frameUrl = objectUrl;
                state.frameMeta = {
                    frameId: result.meta.frameId,
                    itemId: result.meta.itemId,
                    positionTicks: result.meta.positionTicks,
                    width: result.meta.width,
                    height: result.meta.height,
                    source: result.meta.source,
                    receivedAt: now()
                };
                state.framesReceived++;
                state.lastFrameAt = now();
                state.failureCount = 0;
                state.backoffMs = frameIntervalMs;
                state.lastError = null;
                state.statusKind = loop ? 'streaming' : 'held';
                state.statusMessage = loop ? 'Live video background active.' : 'Paused on the PC — background held.';
                state.inFlight = false;
                state.abortController = null;
                try {
                    if (typeof options.onFrame === 'function') {
                        options.onFrame(objectUrl, state.frameMeta, oldUrl);
                    }
                } catch (e) { /* ignore */ }
                if (oldUrl) {
                    setTimer(function () {
                        try { revokeObjectURL(oldUrl); } catch (e) { /* ignore */ }
                    }, 250);
                }
                emitStatus();
                if (loop && state.sync && state.sync.mode === 'stream' && seq === state.reqSeq) {
                    scheduleNext(frameIntervalMs);
                }
            }).catch(function (error) {
                if (state.disposed || seq !== state.reqSeq) return;
                clearRequestTimeout();
                if (!state.inFlight) return; // aborted or already handled by http error path
                state.inFlight = false;
                state.abortController = null;
                var aborted = error && (error.name === 'AbortError' || /abort/i.test(String(error.message || '')));
                var message = aborted
                    ? 'The live video background timed out waiting for the PC.'
                    : 'Live video background connection failed. Retrying…';
                applyFailure(seq, { code: aborted ? 'TIMEOUT' : 'NETWORK_ERROR', message: message }, loop);
            });
        }

        function syncNow() {
            if (state.disposed) return publicStatus();
            var ctx = {};
            try {
                ctx = typeof options.getContext === 'function' ? (options.getContext() || {}) : {};
            } catch (e) { ctx = { connected: false }; }
            var nowMs = now();
            var playback = ctx.playback || null;
            var transition = detectTransition(state.playbackPrev, playback, nowMs);
            state.playbackPrev = playbackSnapshot(playback, nowMs);
            state.context = ctx;
            var next = resolveSyncState({
                enabled: state.enabled,
                opacity: state.opacity,
                connected: ctx.connected !== false,
                authenticated: ctx.authenticated !== false,
                connectionLost: ctx.connectionLost === true,
                libraryOpen: ctx.libraryOpen === true,
                appVisible: ctx.appVisible !== false,
                playback: playback
            });
            var previousSync = state.sync;
            state.sync = next;

            var mediaChanged = transition.mediaChanged ||
                (next.itemId && state.activeItemId && next.itemId !== state.activeItemId);
            if (mediaChanged || (!next.show && state.activeItemId)) {
                state.activeItemId = next.show ? (next.itemId || '') : '';
                state.blockedKey = '';
            }
            if (next.itemId && !state.activeItemId) state.activeItemId = next.itemId;

            if (!next.show || next.clear) {
                if (mediaChanged || state.frameUrl || state.inFlight || state.timer !== null) {
                    clearFrameAndAbort(true);
                } else {
                    stopTimer();
                }
                state.statusKind = next.reason === 'disabled' ? 'disabled' :
                    next.reason === 'unsupported' || next.reason === 'unavailable' ? 'unsupported' :
                    next.reason === 'disconnected' ? 'offline' : 'idle';
                state.statusMessage = next.message || 'Live video background is idle.';
                state.lastError = null;
                emitStatus();
                return publicStatus();
            }

            // Never leave the previous media's frame visible while the new
            // media item's first frame is being fetched.
            if (mediaChanged) clearFrameAndAbort(true);

            // If the receiver explicitly said this item/playback is unsupported,
            // don't hammer it; wait for a media or play-state change.
            if (state.blockedKey) {
                var blockedParts = state.blockedKey.split('|');
                var blockedItem = blockedParts[1] || '';
                var blockedState = blockedParts[2] || '';
                var currentState = next.isPaused ? 'paused' : 'playing';
                if (blockedItem === (next.itemId || '') && blockedState === currentState) {
                    emitStatus();
                    return publicStatus();
                }
                state.blockedKey = '';
            }

            if (next.mode === 'hold') {
                var needsPausedFrame = transition.paused || transition.seeked ||
                    transition.mediaChanged || !state.frameUrl || mediaChanged;
                if (state.inFlight || state.timer !== null) {
                    stopTimer();
                    abortInFlight();
                    state.inFlight = false;
                }
                if (needsPausedFrame) {
                    maybeFetch();
                } else {
                    state.statusKind = 'held';
                    state.statusMessage = next.message;
                    emitStatus();
                }
                return publicStatus();
            }

            // Streaming (videoplaying): fetch immediately on resume/seek/media
            // change or first frame; otherwise keep the steady 2 fps cadence.
            // While retry/backoff is pending after failures, do not let the
            // periodic status updates bypass the backoff timer.
            var recovering = state.failureCount > 0 && (state.timer !== null || state.inFlight);
            var immediate = transition.resumed || transition.seeked || transition.mediaChanged ||
                mediaChanged || ((!state.frameUrl || !previousSync || previousSync.mode !== 'stream') && !recovering);
            if (transition.resumed) {
                state.failureCount = 0;
                state.backoffMs = frameIntervalMs;
                state.lastError = null;
            }
            if (immediate) {
                if (state.inFlight) {
                    // A stale request from before the seek/resume is in flight.
                    abortInFlight();
                    state.inFlight = false;
                }
                stopTimer();
                maybeFetch();
            } else if (state.timer === null && !state.inFlight) {
                scheduleNext(frameIntervalMs);
            }
            emitStatus();
            return publicStatus();
        }

        function setEnabled(enabled, persist) {
            state.enabled = normalizeEnabled(enabled, state.enabled);
            if (persist !== false) saveEnabled(storage, state.enabled);
            state.blockedKey = '';
            return syncNow();
        }

        function setOpacity(value, persist) {
            state.opacity = normalizeOpacity(value, state.opacity);
            if (persist !== false) saveOpacity(storage, state.opacity);
            applyOpacity();
            emitStatus();
            return state.opacity;
        }

        function handleConnectionLost() {
            state.context = null;
            state.sync = resolveSyncState({
                enabled: state.enabled, opacity: state.opacity, connected: false, connectionLost: true
            });
            state.playbackPrev = null;
            clearFrameAndAbort(true);
            state.statusKind = 'offline';
            state.statusMessage = 'Connection to the PC was lost.';
            emitStatus();
            return publicStatus();
        }

        function destroy() {
            if (state.disposed) return;
            clearFrameAndAbort(false);
            state.disposed = true;
            stopTimer();
        }

        applyOpacity();

        return {
            syncNow: syncNow,
            setEnabled: setEnabled,
            setOpacity: setOpacity,
            handleConnectionLost: handleConnectionLost,
            destroy: destroy,
            refresh: function () { return syncNow(); },
            getSettings: function () { return { enabled: state.enabled, opacity: state.opacity }; },
            getStatus: publicStatus
        };
    }

    var api = {
        STORAGE_ENABLED: STORAGE_ENABLED,
        STORAGE_OPACITY: STORAGE_OPACITY,
        DEFAULT_ENABLED: DEFAULT_ENABLED,
        DEFAULT_OPACITY: DEFAULT_OPACITY,
        MIN_OPACITY: MIN_OPACITY,
        MAX_OPACITY: MAX_OPACITY,
        FRAME_INTERVAL_MS: FRAME_INTERVAL_MS,
        SEEK_THRESHOLD_TICKS: SEEK_THRESHOLD_TICKS,
        TERMINAL_CODES: TERMINAL_CODES,
        normalizeOpacity: normalizeOpacity,
        normalizeEnabled: normalizeEnabled,
        readSettings: readSettings,
        saveEnabled: saveEnabled,
        saveOpacity: saveOpacity,
        resolveSyncState: resolveSyncState,
        detectTransition: detectTransition,
        createLiveBackgroundController: createLiveBackgroundController
    };

    if (typeof module !== 'undefined' && module.exports) module.exports = api;
    if (root) root.MediaRemoteLiveBackground = api;
})(typeof window !== 'undefined' ? window : (typeof globalThis !== 'undefined' ? globalThis : this));
