/* Code-level tests for the synchronized live video background and glass
 * appearance logic. Run: node tests/RemoteLibraryTests/live_background.test.js
 * Zero external dependencies; exercises the real live-background.js module and
 * verifies the Android WebView / Windows receiver wiring. */
'use strict';

const assert = require('assert');
const fs = require('fs');
const path = require('path');
const bg = require('../../android/app/src/main/assets/www/live-background.js');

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

const ROOT = path.resolve(__dirname, '..', '..');
const read = (...parts) => fs.readFileSync(path.join(ROOT, ...parts), 'utf8');
const html = read('android', 'app', 'src', 'main', 'assets', 'www', 'index.html');
const appJs = read('android', 'app', 'src', 'main', 'assets', 'www', 'app.js');
const css = read('android', 'app', 'src', 'main', 'assets', 'www', 'styles.css');
const mainActivity = read('android', 'app', 'src', 'main', 'java', 'com', 'mediaremote', 'app', 'MainActivity.kt');

const flush = () => new Promise(resolve => setImmediate(resolve));

function createClock() {
    let now = 1000;
    let seq = 0;
    const timers = new Map();
    return {
        now: () => now,
        setTimeout(fn, ms) {
            const id = ++seq;
            timers.set(id, { at: now + Math.max(0, Number(ms) || 0), fn });
            return id;
        },
        clearTimeout(id) { timers.delete(id); },
        advance(ms) {
            now += Math.max(0, ms);
            for (;;) {
                const due = [...timers.entries()].filter(([, t]) => t.at <= now)
                    .sort((a, b) => a[1].at - b[1].at);
                if (!due.length) break;
                const [id, timer] = due[0];
                timers.delete(id);
                timer.fn();
            }
        },
        pendingCount: () => timers.size
    };
}

function createStorage(initial) {
    const data = Object.assign({}, initial || {});
    return {
        data,
        getItem(key) { return Object.prototype.hasOwnProperty.call(data, key) ? data[key] : null; },
        setItem(key, value) { data[key] = String(value); },
        removeItem(key) { delete data[key]; }
    };
}

function playing(overrides) {
    return Object.assign({
        hasMedia: true, isPlaying: true, isPaused: false, isAudio: false,
        playbackState: 'playing', itemId: 'movie-1', positionTicks: 200000000,
        livePreview: { supported: true, available: true, mode: 'snapshot', fps: 2, maxWidth: 480 }
    }, overrides || {});
}

function paused(overrides) {
    return playing(Object.assign({ isPlaying: false, isPaused: true, playbackState: 'paused' }, overrides || {}));
}

function makeResponse(options) {
    options = options || {};
    const status = options.status || 200;
    const headers = {};
    Object.keys(options.headers || {}).forEach(k => { headers[k.toLowerCase()] = String(options.headers[k]); });
    return {
        ok: status >= 200 && status < 300,
        status,
        headers: { get(name) { return headers[String(name).toLowerCase()] || null; } },
        blob() { return Promise.resolve({ mock: true, size: 128 }); },
        text() { return Promise.resolve(typeof options.text === 'string' ? options.text : JSON.stringify(options.body || {})); }
    };
}

function frameResponse(frameNumber, itemId, positionTicks, overrides) {
    return makeResponse(Object.assign({
        status: 200,
        headers: {
            'Content-Type': 'image/jpeg',
            'X-Preview-Frame-Id': String(frameNumber),
            'X-Preview-Item-Id': encodeURIComponent(itemId || 'movie-1'),
            'X-Preview-Position-Ticks': String(positionTicks || 200000000),
            'X-Preview-Width': '480',
            'X-Preview-Height': '270',
            'X-Preview-Source': 'internal'
        }
    }, overrides || {}));
}

function createHarness(options) {
    options = options || {};
    const clock = options.clock || createClock();
    const storage = options.storage || createStorage();
    const frames = [];
    const clears = [];
    const revoked = [];
    const statuses = [];
    const fetches = [];
    const doc = {
        documentElement: {
            style: {
                props: {},
                setProperty(name, value) { this.props[name] = String(value); }
            }
        }
    };
    const ctx = {
        connected: true,
        authenticated: true,
        connectionLost: false,
        libraryOpen: false,
        appVisible: true,
        host: '192.168.0.104',
        port: 8765,
        token: 'token-1',
        pin: '1234',
        playback: playing()
    };
    let blobSeq = 0;
    let responder = options.responder || function (fetchNumber) {
        return frameResponse(fetchNumber, ctx.playback.itemId, ctx.playback.positionTicks);
    };
    const controller = bg.createLiveBackgroundController({
        document: doc,
        window: {},
        storage,
        now: clock.now,
        setTimeout: (fn, ms) => clock.setTimeout(fn, ms),
        clearTimeout: id => clock.clearTimeout(id),
        frameIntervalMs: options.frameIntervalMs || 500,
        maxBackoffMs: options.maxBackoffMs || 8000,
        getContext: () => ctx,
        fetch: (url, init) => {
            fetches.push({ url: url, init: init });
            const result = responder(fetches.length, url, init, ctx);
            if (result && typeof result.then === 'function') return result;
            return Promise.resolve(result);
        },
        createObjectURL: () => 'blob:preview-' + (++blobSeq),
        revokeObjectURL: url => { revoked.push(url); },
        onFrame: (url, meta) => { frames.push({ url: url, meta: meta }); },
        onClear: () => { clears.push(true); },
        onStatus: status => { statuses.push(status); }
    });
    return {
        clock, storage, frames, clears, revoked, statuses, fetches, doc, ctx, controller,
        setResponder(fn) { responder = fn; }
    };
}

(async () => {
    await test('Opacity clamp, percent handling and persistence are stable across restarts', () => {
        assert.strictEqual(bg.normalizeOpacity(0.55), 0.55);
        assert.strictEqual(bg.normalizeOpacity('42%'), 0.42);
        assert.strictEqual(bg.normalizeOpacity(80), 0.8);
        assert.strictEqual(bg.normalizeOpacity(0.01), bg.MIN_OPACITY);
        assert.strictEqual(bg.normalizeOpacity(1.5), bg.MAX_OPACITY);
        assert.strictEqual(bg.normalizeOpacity('garbage', 0.6), 0.6);
        assert.strictEqual(bg.normalizeEnabled('false', true), false);
        assert.strictEqual(bg.normalizeEnabled('0', true), false);
        assert.strictEqual(bg.normalizeEnabled('on', false), true);

        const storage = createStorage();
        bg.saveOpacity(storage, 0.37);
        bg.saveEnabled(storage, false);
        assert.strictEqual(storage.getItem(bg.STORAGE_OPACITY), '0.37');
        assert.strictEqual(storage.getItem(bg.STORAGE_ENABLED), 'false');
        const restored = bg.readSettings(storage);
        assert.strictEqual(restored.opacity, 0.37);
        assert.strictEqual(restored.enabled, false);
        assert.strictEqual(bg.readSettings(null).opacity, bg.DEFAULT_OPACITY);
        assert.strictEqual(bg.readSettings(null).enabled, bg.DEFAULT_ENABLED);
    });

    await test('resolveSyncState gates display on settings, lifecycle, library, media type and capability', () => {
        const base = { enabled: true, opacity: 0.55, connected: true, authenticated: true, appVisible: true, libraryOpen: false };
        let state = bg.resolveSyncState(Object.assign({}, base, { playback: playing() }));
        assert.strictEqual(state.mode, 'stream');
        assert.strictEqual(state.show, true);
        assert.strictEqual(state.clear, false);
        assert.strictEqual(state.reason, 'playing');

        state = bg.resolveSyncState(Object.assign({}, base, { enabled: false, playback: playing() }));
        assert.strictEqual(state.mode, 'idle');
        assert.strictEqual(state.clear, true);
        assert.strictEqual(state.reason, 'disabled');

        state = bg.resolveSyncState(Object.assign({}, base, { connected: false, playback: playing() }));
        assert.strictEqual(state.reason, 'disconnected');
        assert.strictEqual(state.clear, true);

        state = bg.resolveSyncState(Object.assign({}, base, { connectionLost: true, playback: playing() }));
        assert.strictEqual(state.reason, 'disconnected');

        state = bg.resolveSyncState(Object.assign({}, base, { appVisible: false, playback: playing() }));
        assert.strictEqual(state.reason, 'hidden');
        assert.strictEqual(state.clear, true);

        state = bg.resolveSyncState(Object.assign({}, base, { libraryOpen: true, playback: playing() }));
        assert.strictEqual(state.reason, 'library');
        assert.strictEqual(state.clear, true, 'library view stops background so artwork is untouched');

        state = bg.resolveSyncState(Object.assign({}, base, { playback: null }));
        assert.strictEqual(state.reason, 'no-media');
        assert.strictEqual(state.clear, true);

        state = bg.resolveSyncState(Object.assign({}, base, { playback: playing({ isAudio: true }) }));
        assert.strictEqual(state.reason, 'audio');
        assert.strictEqual(state.clear, true);

        state = bg.resolveSyncState(Object.assign({}, base, { playback: playing({ playbackState: 'stopped' }) }));
        assert.strictEqual(state.reason, 'stopped');
        assert.strictEqual(state.clear, true);

        state = bg.resolveSyncState(Object.assign({}, base, {
            playback: playing({ livePreview: { supported: false, code: 'UNSUPPORTED', message: 'No preview' } })
        }));
        assert.strictEqual(state.reason, 'unsupported');
        assert.strictEqual(state.clear, true);
        assert.strictEqual(state.message, 'No preview');

        state = bg.resolveSyncState(Object.assign({}, base, {
            playback: playing({ livePreview: { supported: true, available: false, code: 'PREVIEW_UNAVAILABLE' } })
        }));
        assert.strictEqual(state.reason, 'unavailable');
        assert.strictEqual(state.clear, true);

        state = bg.resolveSyncState(Object.assign({}, base, { playback: paused() }));
        assert.strictEqual(state.mode, 'hold');
        assert.strictEqual(state.show, true);
        assert.strictEqual(state.clear, false);
        assert.strictEqual(state.reason, 'paused');
    });

    await test('detectTransition reports media changes, pause/resume, seeks and ignores normal playback drift', () => {
        const prev = { itemId: 'movie-1', positionTicks: 100000000, isPlaying: true, isPaused: false, hasMedia: true, at: 1000 };
        let t = bg.detectTransition(prev, playing({ positionTicks: 105000000 }), 1500);
        assert.strictEqual(t.seeked, false, '0.5s playback advance is not a seek');
        assert.strictEqual(t.mediaChanged, false);
        t = bg.detectTransition(prev, playing({ positionTicks: 140000000 }), 1500);
        assert.strictEqual(t.seeked, true, 'large jump is a seek');
        t = bg.detectTransition(prev, paused({ positionTicks: 100000000 }), 1500);
        assert.strictEqual(t.paused, true);
        assert.strictEqual(t.seeked, false);
        const prevPaused = { itemId: 'movie-1', positionTicks: 100000000, isPlaying: false, isPaused: true, hasMedia: true, at: 1000 };
        t = bg.detectTransition(prevPaused, playing({ positionTicks: 100000000 }), 1500);
        assert.strictEqual(t.resumed, true);
        t = bg.detectTransition(prevPaused, paused({ positionTicks: 150000000 }), 1500);
        assert.strictEqual(t.seeked, true, 'seek while paused is detected');
        t = bg.detectTransition(prev, playing({ itemId: 'movie-2', positionTicks: 0 }), 1500);
        assert.strictEqual(t.mediaChanged, true);
    });

    await test('Streaming fetches authenticated low-fps frames, follows pause, seek, resume, media change and stop', async () => {
        const h = createHarness();
        h.ctx.playback = playing({ positionTicks: 200000000 });
        h.controller.syncNow();
        assert.strictEqual(h.fetches.length, 1);
        assert.strictEqual(h.fetches[0].url, 'http://192.168.0.104:8765/api/live/frame');
        assert.strictEqual(h.fetches[0].init.headers.Authorization, 'Bearer token-1');
        assert.strictEqual(h.fetches[0].init.cache, 'no-store');
        await flush();
        assert.strictEqual(h.frames.length, 1);
        assert.strictEqual(h.frames[0].meta.itemId, 'movie-1');
        assert.strictEqual(h.frames[0].meta.width, 480);
        assert.strictEqual(h.frames[0].meta.source, 'internal');
        assert.strictEqual(h.controller.getStatus().statusKind, 'streaming');

        // Next frame is scheduled by the 500ms preview interval, not a burst.
        assert.ok(h.clock.pendingCount() >= 1);
        h.clock.advance(499);
        await flush();
        assert.strictEqual(h.fetches.length, 1);
        h.clock.advance(1);
        await flush();
        assert.strictEqual(h.fetches.length, 2);
        assert.strictEqual(h.frames.length, 2);
        h.clock.advance(250);
        await flush();
        assert.deepStrictEqual(h.revoked, ['blob:preview-1'], 'old object URL is revoked after the new frame');

        // Pause: stop the loop, keep the frozen frame, fetch one exact paused frame.
        h.ctx.playback = paused({ positionTicks: 200000000 });
        h.clock.advance(500);
        h.controller.syncNow();
        await flush();
        const fetchesAtPause = h.fetches.length;
        assert.strictEqual(h.clears.length, 0, 'paused keeps the displayed frame');
        assert.strictEqual(h.frames[h.frames.length - 1].meta.positionTicks, 200000000);
        h.clock.advance(4000);
        await flush();
        assert.strictEqual(h.fetches.length, fetchesAtPause, 'no background streaming while paused');

        // Seek while paused fetches exactly one updated paused frame.
        h.ctx.playback = paused({ positionTicks: 500000000 });
        h.controller.syncNow();
        await flush();
        assert.strictEqual(h.fetches.length, fetchesAtPause + 1);
        assert.strictEqual(h.frames[h.frames.length - 1].meta.positionTicks, 500000000);
        h.clock.advance(2000);
        await flush();
        assert.strictEqual(h.fetches.length, fetchesAtPause + 1);

        // Resume: immediate fresh frame then the 2 fps stream cadence resumes.
        h.ctx.playback = playing({ positionTicks: 500000000 });
        h.controller.syncNow();
        await flush();
        assert.strictEqual(h.fetches.length, fetchesAtPause + 2);
        const beforeCadence = h.fetches.length;
        h.clock.advance(500);
        await flush();
        assert.strictEqual(h.fetches.length, beforeCadence + 1);

        // Media change clears the old background and requests the new item.
        h.ctx.playback = playing({ itemId: 'movie-2', positionTicks: 10000000 });
        h.controller.syncNow();
        assert.ok(h.clears.length >= 1, 'old media frame cleared');
        await flush();
        assert.strictEqual(h.frames[h.frames.length - 1].meta.itemId, 'movie-2');

        // A late frame for the previous media is ignored.
        const framesBeforeStale = h.frames.length;
        h.setResponder(n => frameResponse(n, 'movie-1', 1234));
        h.clock.advance(500);
        await flush();
        assert.strictEqual(h.frames.length, framesBeforeStale, 'stale previous-media frame never shown');

        // Stop clears the background and stops all requests.
        h.setResponder(n => frameResponse(n, 'movie-2', 15000000));
        h.ctx.playback = { hasMedia: false, isPlaying: false, isPaused: false, isAudio: false, playbackState: 'idle' };
        h.controller.syncNow();
        const clearsAfterStop = h.clears.length;
        assert.ok(clearsAfterStop >= 1);
        const fetchesAfterStop = h.fetches.length;
        h.clock.advance(5000);
        await flush();
        assert.strictEqual(h.fetches.length, fetchesAfterStop, 'stopped playback never polls');
        assert.strictEqual(h.controller.getStatus().frameUrl, '');
    });

    await test('Disabling, hiding the app, opening the library and losing connection clear and stop streaming', async () => {
        const h = createHarness();
        h.controller.syncNow();
        await flush();
        assert.strictEqual(h.frames.length, 1);

        h.ctx.appVisible = false;
        h.controller.syncNow();
        assert.ok(h.clears.length >= 1);
        const afterHide = h.fetches.length;
        h.clock.advance(3000);
        await flush();
        assert.strictEqual(h.fetches.length, afterHide, 'hidden app does not stream');
        h.ctx.appVisible = true;
        h.controller.syncNow();
        await flush();
        assert.strictEqual(h.fetches.length, afterHide + 1, 'visible app resumes immediately');

        h.ctx.libraryOpen = true;
        h.controller.syncNow();
        assert.ok(h.clears.length >= 2, 'library view clears background');
        const afterLibrary = h.fetches.length;
        h.clock.advance(2000);
        await flush();
        assert.strictEqual(h.fetches.length, afterLibrary);
        h.ctx.libraryOpen = false;
        h.controller.syncNow();
        await flush();
        assert.strictEqual(h.fetches.length, afterLibrary + 1);

        const beforeDisable = h.clears.length;
        h.controller.setEnabled(false);
        assert.strictEqual(h.controller.getSettings().enabled, false);
        assert.strictEqual(h.storage.getItem(bg.STORAGE_ENABLED), 'false');
        assert.ok(h.clears.length > beforeDisable);
        const afterDisable = h.fetches.length;
        h.clock.advance(3000);
        await flush();
        assert.strictEqual(h.fetches.length, afterDisable, 'disabled feature never streams');
        h.controller.setEnabled(true);
        await flush();
        assert.strictEqual(h.fetches.length, afterDisable + 1);
        assert.strictEqual(h.storage.getItem(bg.STORAGE_ENABLED), 'true');

        const beforeLost = h.clears.length;
        h.controller.handleConnectionLost();
        assert.ok(h.clears.length > beforeLost);
        assert.strictEqual(h.controller.getStatus().statusKind, 'offline');
        const afterLost = h.fetches.length;
        h.clock.advance(3000);
        await flush();
        assert.strictEqual(h.fetches.length, afterLost, 'connection loss stops requests');
    });

    await test('Network failures back off, keep the last frame briefly, clear after repeated failures and recover', async () => {
        const h = createHarness();
        h.responder = null;
        h.setResponder(n => n === 1 ? frameResponse(n, 'movie-1', 200000000) : Promise.reject(new Error('network down')));
        h.controller.syncNow();
        await flush();
        assert.strictEqual(h.frames.length, 1);

        h.clock.advance(500);
        await flush();
        assert.strictEqual(h.controller.getStatus().failureCount, 1);
        assert.strictEqual(h.clears.length, 0, 'one transient failure keeps last frame');
        assert.strictEqual(h.controller.getStatus().frameUrl, 'blob:preview-1');
        const duringBackoff = h.fetches.length;
        h.controller.syncNow();
        await flush();
        assert.strictEqual(h.fetches.length, duringBackoff, 'status updates do not bypass failure backoff');

        h.clock.advance(500);
        await flush();
        assert.strictEqual(h.controller.getStatus().failureCount, 2);
        assert.strictEqual(h.clears.length, 0);

        h.clock.advance(1000);
        await flush();
        assert.strictEqual(h.controller.getStatus().failureCount, 3);
        assert.ok(h.clears.length >= 1, 'repeated failures clear stale frame gracefully');
        assert.strictEqual(h.controller.getStatus().statusKind, 'error-cleared');

        // Backoff retry recovers and resumes the stream.
        h.setResponder(n => frameResponse(n, 'movie-1', 205000000));
        h.clock.advance(10000);
        await flush();
        assert.ok(h.frames.length >= 2, 'recovered after backoff');
        assert.strictEqual(h.controller.getStatus().failureCount, 0);
        assert.strictEqual(h.controller.getStatus().statusKind, 'streaming');
        const afterRecovery = h.fetches.length;
        h.clock.advance(500);
        await flush();
        assert.strictEqual(h.fetches.length, afterRecovery + 1, 'cadence restored after recovery');
    });

    await test('Unsupported, audio and unauthorized responses are handled without request storms', async () => {
        const unsupported = createHarness();
        unsupported.setResponder(() => makeResponse({ status: 422, body: { code: 'PREVIEW_UNSUPPORTED', message: 'No preview for this player.' } }));
        unsupported.controller.syncNow();
        await flush();
        assert.strictEqual(unsupported.controller.getStatus().statusKind, 'unsupported');
        assert.strictEqual(unsupported.controller.getStatus().show, false);
        const afterUnsupported = unsupported.fetches.length;
        unsupported.clock.advance(10000);
        await flush();
        assert.strictEqual(unsupported.fetches.length, afterUnsupported, 'unsupported playback is not hammered');
        unsupported.controller.syncNow();
        await flush();
        assert.strictEqual(unsupported.fetches.length, afterUnsupported, 'same unsupported item stays blocked');
        unsupported.setResponder(n => frameResponse(n, 'movie-9', 1000));
        unsupported.ctx.playback = playing({ itemId: 'movie-9', positionTicks: 1000 });
        unsupported.controller.syncNow();
        await flush();
        assert.strictEqual(unsupported.fetches.length, afterUnsupported + 1, 'new media retries preview');

        const unauthorized = createHarness();
        unauthorized.setResponder(() => makeResponse({ status: 401, body: { code: 'AUTH_REQUIRED', message: 'Sign in again.' } }));
        unauthorized.controller.syncNow();
        await flush();
        assert.strictEqual(unauthorized.controller.getStatus().statusKind, 'unauthorized');
        assert.strictEqual(unauthorized.controller.getStatus().error.code, 'AUTH_REQUIRED');
        const after401 = unauthorized.fetches.length;
        unauthorized.clock.advance(10000);
        await flush();
        assert.strictEqual(unauthorized.fetches.length, after401);
    });

    await test('Opacity changes apply immediately, persist through localStorage and survive controller restart', async () => {
        const storage = createStorage();
        const h = createHarness({ storage: storage });
        assert.strictEqual(h.controller.getSettings().opacity, bg.DEFAULT_OPACITY);
        assert.strictEqual(h.doc.documentElement.style.props['--glass-opacity'], '0.55');

        const applied = h.controller.setOpacity(0.31);
        assert.strictEqual(applied, 0.31);
        assert.strictEqual(storage.getItem(bg.STORAGE_OPACITY), '0.31');
        assert.strictEqual(h.doc.documentElement.style.props['--glass-opacity'], '0.31');
        assert.strictEqual(h.doc.documentElement.style.props['--glass-opacity-percent'], '31%');

        const restarted = createHarness({ storage: storage });
        assert.strictEqual(restarted.controller.getSettings().opacity, 0.31);
        assert.strictEqual(restarted.doc.documentElement.style.props['--glass-opacity'], '0.31');

        restarted.controller.setOpacity('5%');
        assert.strictEqual(restarted.controller.getSettings().opacity, bg.MIN_OPACITY);
        restarted.controller.setOpacity(1.2);
        assert.strictEqual(restarted.controller.getSettings().opacity, bg.MAX_OPACITY);
        assert.strictEqual(storage.getItem(bg.STORAGE_OPACITY), String(bg.MAX_OPACITY));
    });

    await test('Android WebView and receiver wiring exposes live background, settings opacity and lifecycle bridge', () => {
        assert.ok(html.indexOf('id="liveBackground"') >= 0);
        assert.ok(html.indexOf('id="liveBgFrameA"') >= 0 && html.indexOf('id="liveBgFrameB"') >= 0);
        assert.ok(html.indexOf('live-background.js') >= 0 &&
            html.indexOf('live-background.js') < html.indexOf('app.js'), 'live background module loads before app.js');
        assert.ok(html.indexOf('Background Appearance') >= 0);
        assert.ok(html.indexOf('id="liveVideoEnabledToggle"') >= 0);
        assert.ok(html.indexOf('id="glassOpacitySlider"') >= 0);
        assert.ok(html.indexOf('min="25"') >= 0 && html.indexOf('max="95"') >= 0);
        assert.ok(appJs.indexOf('initializeLiveBackground') >= 0 && appJs.indexOf('syncLiveBackground') >= 0);
        assert.ok(appJs.indexOf('__onRemoteLifecycle') >= 0);
        assert.ok(appJs.indexOf('liveVideoEnabledToggle') >= 0 && appJs.indexOf('glassOpacitySlider') >= 0);
        assert.ok(mainActivity.indexOf('notifyRemoteLifecycle') >= 0 &&
            mainActivity.indexOf('window.__onRemoteLifecycle') >= 0);
        assert.ok(css.indexOf('--glass-opacity') >= 0 && css.indexOf('backdrop-filter') >= 0);
        assert.ok(css.indexOf('.live-background') >= 0 && css.indexOf('.settings-slider') >= 0);
        assert.ok(css.indexOf('.library-view .media-art-img') >= 0 && css.indexOf('opacity: 1 !important') >= 0,
            'library artwork is explicitly protected from transparency changes');
        assert.ok(html.indexOf('data-sort="shuffle"') >= 0 && html.indexOf('id="libraryGrid"') >= 0,
            'existing library controls preserved');
    });

    console.log('');
    console.log(`RESULT: ${passed} passed, ${failures.length} failed`);
    if (failures.length) {
        for (const failure of failures) console.log('---\n' + failure);
        process.exitCode = 1;
    }
})();
