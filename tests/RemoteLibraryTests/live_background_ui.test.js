/* UI-level tests for Background Appearance + live video background wiring in
 * the real Android WebView app.js. Run:
 * node tests/RemoteLibraryTests/live_background_ui.test.js */
'use strict';

const assert = require('assert');
const fs = require('fs');
const path = require('path');
const vm = require('vm');

const ROOT = path.resolve(__dirname, '..', '..');
const HTML = fs.readFileSync(path.join(ROOT, 'android', 'app', 'src', 'main', 'assets', 'www', 'index.html'), 'utf8');
const LIBRARY_JS = fs.readFileSync(path.join(ROOT, 'android', 'app', 'src', 'main', 'assets', 'www', 'library.js'), 'utf8');
const LIVE_JS = fs.readFileSync(path.join(ROOT, 'android', 'app', 'src', 'main', 'assets', 'www', 'live-background.js'), 'utf8');
const APP_JS = fs.readFileSync(path.join(ROOT, 'android', 'app', 'src', 'main', 'assets', 'www', 'app.js'), 'utf8');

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

class ClassList {
    constructor() { this.set = new Set(); }
    add(...names) { names.forEach(n => this.set.add(n)); }
    remove(...names) { names.forEach(n => this.set.delete(n)); }
    contains(name) { return this.set.has(name); }
    toggle(name, force) {
        if (force === undefined) force = !this.set.has(name);
        if (force) this.set.add(name); else this.set.delete(name);
        return force;
    }
}

class ElementMock {
    constructor(tag, id) {
        this.tagName = String(tag || 'div').toUpperCase();
        this.id = id || '';
        this.hidden = false;
        this.textContent = '';
        this.value = '';
        this.checked = false;
        this.disabled = false;
        this.src = '';
        this.children = [];
        this.parentNode = null;
        this.attributes = {};
        this.listeners = {};
        this.classList = new ClassList();
        this.style = { setProperty(k, v) { this[k] = v; } };
        this.dataset = {};
        this.scrollTop = 0;
        this.scrollHeight = 200;
        this.clientHeight = 300;
        this.clientWidth = 400;
        this.actualWidth = 400;
        this.actualHeight = 300;
        this._innerHTML = '';
    }
    set className(v) { this.classList.set = new Set(String(v || '').split(/\s+/).filter(Boolean)); }
    get className() { return [...this.classList.set].join(' '); }
    set innerHTML(v) { this._innerHTML = String(v || ''); if (v === '') this.children = []; }
    get innerHTML() { return this._innerHTML; }
    appendChild(child) { child.parentNode = this; this.children.push(child); return child; }
    removeChild(child) { const i = this.children.indexOf(child); if (i >= 0) this.children.splice(i, 1); return child; }
    setAttribute(name, value) {
        this.attributes[name] = String(value);
        if (name === 'hidden') this.hidden = true;
        if (name === 'src') this.src = String(value);
    }
    getAttribute(name) { return Object.prototype.hasOwnProperty.call(this.attributes, name) ? this.attributes[name] : null; }
    removeAttribute(name) {
        delete this.attributes[name];
        if (name === 'hidden') this.hidden = false;
        if (name === 'src') this.src = '';
    }
    addEventListener(type, fn) { (this.listeners[type] || (this.listeners[type] = [])).push(fn); }
    removeEventListener() { }
    dispatch(type, event) {
        const ev = Object.assign({ preventDefault() { }, stopPropagation() { }, target: this }, event || {});
        for (const fn of (this.listeners[type] || []).slice()) fn(ev);
    }
    click() { this.dispatch('click', {}); }
    focus() { }
    blur() { }
    querySelectorAll() { return []; }
    querySelector() { return null; }
    closest() { return null; }
    getBoundingClientRect() { return { left: 0, top: 0, width: 400, height: 300 }; }
    scrollTo() { }
    getContext() { return null; }
}

function parseIds() {
    const ids = {};
    const tagRegex = /<[^>]*\bid="([^"]+)"[^>]*>/g;
    let match;
    while ((match = tagRegex.exec(HTML)) !== null) {
        const tag = match[0];
        const tagName = /^<([a-zA-Z0-9-]+)/.exec(tag);
        const el = new ElementMock(tagName ? tagName[1] : 'div', match[1]);
        el.hidden = /\shidden(?:\s|>|=)/.test(tag);
        ids[match[1]] = el;
    }
    return ids;
}

const tick = ms => new Promise(resolve => setTimeout(resolve, ms || 0));
async function waitFor(condition, timeoutMs) {
    const deadline = Date.now() + (timeoutMs || 1500);
    while (Date.now() < deadline) {
        if (condition()) return true;
        await tick(10);
    }
    return condition();
}

function frameResponse(itemId, positionTicks, headers) {
    const map = Object.assign({
        'content-type': 'image/jpeg',
        'x-preview-frame-id': '1',
        'x-preview-item-id': encodeURIComponent(itemId || 'movie-1'),
        'x-preview-position-ticks': String(positionTicks || 0),
        'x-preview-width': '480',
        'x-preview-height': '270',
        'x-preview-source': 'internal'
    }, headers || {});
    return {
        ok: true,
        status: 200,
        headers: { get(name) { return map[String(name).toLowerCase()] || null; } },
        blob() { return Promise.resolve({ mock: true }); },
        text() { return Promise.resolve('{}'); }
    };
}

function boot(options) {
    options = options || {};
    const storage = options.storage || {};
    const ids = parseIds();
    ids.appShell = new ElementMock('div', 'appShell');
    ids.appShell.className = 'app-shell';
    const docListeners = {};
    const winListeners = {};
    const sockets = [];
    const fetchCalls = [];
    let blobSeq = 0;
    let fetchHandler = options.fetchHandler || function () {
        return frameResponse('movie-1', 100000000);
    };
    const documentElement = new ElementMock('html', '');
    const document = {
        readyState: 'complete',
        visibilityState: 'visible',
        documentElement,
        body: new ElementMock('body', ''),
        getElementById(id) { return ids[id] || null; },
        querySelector(sel) { return sel === '.app-shell' ? ids.appShell : null; },
        querySelectorAll() { return []; },
        createElement(tag) { return new ElementMock(tag, ''); },
        createElementNS(ns, tag) { return new ElementMock(tag, ''); },
        addEventListener(type, fn) { (docListeners[type] || (docListeners[type] = [])).push(fn); }
    };
    function URLLike(value, base) { return new URL(value, base); }
    URLLike.createObjectURL = function () { return 'blob:ui-' + (++blobSeq); };
    URLLike.revokeObjectURL = function () { };
    const sandbox = {
        console,
        URL: URLLike,
        AbortController,
        setTimeout,
        clearTimeout,
        setInterval,
        clearInterval,
        performance: { now: () => Date.now() },
        navigator: { vibrate() { } },
        document,
        localStorage: {
            getItem(key) { return Object.prototype.hasOwnProperty.call(storage, key) ? storage[key] : null; },
            setItem(key, value) { storage[key] = String(value); },
            removeItem(key) { delete storage[key]; }
        },
        requestAnimationFrame(callback) { callback(Date.now()); return 1; },
        cancelAnimationFrame() { },
        addEventListener(type, fn) { (winListeners[type] || (winListeners[type] = [])).push(fn); },
        removeEventListener() { }
    };
    sandbox.AndroidRemote = {
        setOverlayOpen() { },
        getDeviceName() { return 'Test Phone'; },
        discover() { },
        discoverEmbyServers() { },
        probeEmbyServer() { },
        getEmbySessionInfo() { return JSON.stringify({ hasSession: false }); },
        saveEmbySession() { return JSON.stringify({ hasSession: false }); },
        clearEmbySession() { },
        openExternalUrl() { },
        embyRequest() { }
    };
    sandbox.WebSocket = class MockWebSocket {
        constructor(url) {
            this.url = url;
            this.readyState = 1;
            this.sent = [];
            this.closed = false;
            sockets.push(this);
            setTimeout(() => { if (this.onopen && !this.closed) this.onopen({}); }, 0);
        }
        send(data) { this.sent.push(JSON.parse(data)); }
        close() {
            if (this.closed) return;
            this.closed = true;
            this.readyState = 3;
            const handler = this.onclose;
            if (handler) setTimeout(() => handler({ code: 1000 }), 0);
        }
    };
    sandbox.fetch = function (url, init) {
        fetchCalls.push({ url: url, init: init || {} });
        let response;
        try { response = fetchHandler(url, init || {}, fetchCalls.length); }
        catch (error) { return Promise.reject(error); }
        return Promise.resolve(response);
    };
    sandbox.window = sandbox;
    sandbox.globalThis = sandbox;
    sandbox.self = sandbox;
    vm.createContext(sandbox);
    vm.runInContext(LIBRARY_JS, sandbox, { filename: 'library.js' });
    vm.runInContext(LIVE_JS, sandbox, { filename: 'live-background.js' });
    vm.runInContext(APP_JS, sandbox, { filename: 'app.js' });
    return {
        win: sandbox,
        el: ids,
        document,
        storage,
        sockets,
        fetchCalls,
        documentElement,
        setFetchHandler(fn) { fetchHandler = fn; },
        fire(type, id, ev) { fireOn(ids[id], type, ev); },
        sendServerMessage(socket, message) {
            if (socket && socket.onmessage) socket.onmessage({ data: JSON.stringify(message) });
        },
        readyPayload(playback) {
            return {
                type: 'ready', authMode: 'token', token: 'remote-token-1',
                user: { id: 'u1', name: 'alice' }, commands: {},
                target: { detected: true, title: 'Emby External Launcher' },
                playback: playback || { hasMedia: false, playbackState: 'idle' }
            };
        }
    };
}

function fireOn(element, type, event) {
    const ev = Object.assign({
        preventDefault() { }, stopPropagation() { }, target: element, currentTarget: element,
        key: '', code: '', button: 0, pointerId: 1, pointerType: 'touch', clientX: 10, clientY: 10,
        originalSource: element
    }, event || {});
    for (const fn of (element.listeners[type] || []).slice()) fn(ev);
}

function connectedPlayback(itemId, positionTicks, extra) {
    return Object.assign({
        hasMedia: true, isPlaying: true, isPaused: false, isAudio: false, canSeek: true,
        positionTicks: positionTicks, durationTicks: 72000000000, volume: 80, isMuted: false,
        itemId: itemId || 'movie-1', mediaType: 'Video', title: 'Movie', subtitle: '',
        chapterTitle: '', playbackState: 'playing',
        livePreview: {
            supported: true, available: true, mode: 'snapshot', fps: 2, maxWidth: 480,
            frameUrl: '/api/live/frame', itemId: itemId || 'movie-1', positionTicks: positionTicks
        }
    }, extra || {});
}

(async () => {
    await test('Settings sheet Background Appearance toggles and opacity slider apply immediately and persist across restart', async () => {
        const storage = {};
        const h = boot({ storage: storage });
        await tick(20);
        assert.strictEqual(h.el.settingsBackdrop.hidden, true);
        h.fire('click', 'settingsBtn');
        assert.strictEqual(h.el.settingsBackdrop.hidden, false);
        assert.strictEqual(h.el.settingsSheet.hidden, false);
        assert.ok(h.document.body.classList.contains('sheet-open'));

        assert.strictEqual(h.el.liveVideoEnabledToggle.checked, true, 'enabled by default');
        assert.strictEqual(h.el.glassOpacitySlider.value, '55');
        assert.strictEqual(h.el.glassOpacityValue.textContent, '55%');
        assert.strictEqual(h.documentElement.style['--glass-opacity'], '0.55');

        // Drag opacity: immediate CSS variable update + persistence.
        h.el.glassOpacitySlider.value = '30';
        h.fire('input', 'glassOpacitySlider');
        assert.strictEqual(h.documentElement.style['--glass-opacity'], '0.30');
        assert.strictEqual(h.documentElement.style['--glass-opacity-percent'], '30%');
        assert.strictEqual(h.el.glassOpacityValue.textContent, '30%');
        assert.strictEqual(storage['mediaRemote.glass.opacity'], '0.3');

        // Disable live video background.
        h.el.liveVideoEnabledToggle.checked = false;
        h.fire('change', 'liveVideoEnabledToggle');
        assert.strictEqual(storage['mediaRemote.background.enabled'], 'false');
        assert.ok(h.el.liveBgStatus.textContent.length > 0);

        h.fire('click', 'closeSettingsBtn');
        assert.strictEqual(h.el.settingsBackdrop.classList.contains('is-open'), false);

        // Restart with the same localStorage: both values restored.
        const restarted = boot({ storage: storage });
        await tick(20);
        assert.strictEqual(restarted.el.liveVideoEnabledToggle.checked, false);
        assert.strictEqual(restarted.el.glassOpacitySlider.value, '30');
        assert.strictEqual(restarted.el.glassOpacityValue.textContent, '30%');
        assert.strictEqual(restarted.documentElement.style['--glass-opacity'], '0.30');
    });

    await test('Live background follows playback sync, pause/resume, media change, stop and connection loss in app UI', async () => {
        const storage = {
            'mediaRemote.connection.v2': JSON.stringify({
                host: '192.168.0.104', port: 8765, pin: '1234', token: 'remote-token-1',
                username: 'alice', authMode: 'token', embyServerUrl: '', embyServerName: '', embyServerId: ''
            })
        };
        const h = boot({ storage: storage });
        await waitFor(() => h.sockets.length > 0 && h.sockets[0].sent.some(m => m.type === 'auth'), 1000);
        const ws = h.sockets[0];
        h.sendServerMessage(ws, h.readyPayload(connectedPlayback('movie-1', 100000000)));
        await waitFor(() => h.fetchCalls.length >= 1, 1000);
        await waitFor(() => h.el.liveBackground.hidden === false, 1000);
        assert.strictEqual(h.fetchCalls[0].url, 'http://192.168.0.104:8765/api/live/frame');
        assert.strictEqual(h.fetchCalls[0].init.headers.Authorization, 'Bearer remote-token-1');
        assert.strictEqual(h.el.liveBackground.hidden, false);
        assert.ok(h.document.body.classList.contains('live-bg-active'));
        const shown = h.el.liveBgFrameA.src || h.el.liveBgFrameB.src;
        assert.ok(/^blob:ui-/.test(shown), 'frame shown from object URL');

        // Pause: one refreshed paused frame, then no more polling.
        h.sendServerMessage(ws, { type: 'status', target: { detected: true }, playback: connectedPlayback('movie-1', 100000000, { isPlaying: false, isPaused: true, playbackState: 'paused' }) });
        await waitFor(() => h.fetchCalls.length >= 2, 1000);
        const pausedFetches = h.fetchCalls.length;
        assert.strictEqual(h.el.liveBackground.hidden, false, 'paused frame stays displayed');
        await tick(750);
        assert.strictEqual(h.fetchCalls.length, pausedFetches, 'no background polling while paused');

        // Resume: polling resumes.
        h.sendServerMessage(ws, { type: 'status', target: { detected: true }, playback: connectedPlayback('movie-1', 100000000) });
        await waitFor(() => h.fetchCalls.length > pausedFetches, 1000);

        // Media change: new item fetched, old frame cleared and background stays visible.
        h.setFetchHandler(() => frameResponse('movie-2', 50000000));
        h.sendServerMessage(ws, { type: 'status', target: { detected: true }, playback: connectedPlayback('movie-2', 50000000) });
        await waitFor(() => h.el.liveBackground.hidden === false, 1000);
        assert.ok(h.fetchCalls.length > pausedFetches + 1);
        assert.strictEqual(h.el.liveBgStatus.getAttribute('data-state'), 'active');

        // Stop: background hidden, no further fetch.
        h.sendServerMessage(ws, { type: 'status', target: { detected: true }, playback: { hasMedia: false, isPlaying: false, isPaused: false, isAudio: false, playbackState: 'idle' } });
        assert.strictEqual(h.el.liveBackground.hidden, true);
        const stoppedFetches = h.fetchCalls.length;
        await tick(650);
        assert.strictEqual(h.fetchCalls.length, stoppedFetches, 'stopped playback stops background fetch');

        // Connection loss: background clears and does not request more frames.
        h.sendServerMessage(ws, { type: 'status', target: { detected: true }, playback: connectedPlayback('movie-2', 50000000) });
        await waitFor(() => h.el.liveBackground.hidden === false, 1000);
        ws.close();
        await waitFor(() => h.el.liveBackground.hidden === true, 1000);
        const lostFetches = h.fetchCalls.length;
        await tick(750);
        assert.strictEqual(h.fetchCalls.length, lostFetches, 'connection loss stops background fetch');
    });

    await test('App lifecycle bridge and library view suspend the live background; artwork view is restored after exit', async () => {
        const storage = {
            'mediaRemote.connection.v2': JSON.stringify({
                host: '192.168.0.104', port: 8765, pin: '1234', token: 'remote-token-1',
                username: 'alice', authMode: 'token', embyServerUrl: '', embyServerName: '', embyServerId: ''
            })
        };
        const h = boot({ storage: storage });
        await waitFor(() => h.sockets.length > 0 && h.sockets[0].sent.some(m => m.type === 'auth'), 1000);
        const ws = h.sockets[0];
        h.sendServerMessage(ws, h.readyPayload(connectedPlayback('movie-1', 100000000)));
        await waitFor(() => h.el.liveBackground.hidden === false, 1000);

        h.win.__onRemoteLifecycle(false);
        assert.strictEqual(h.el.liveBackground.hidden, true, 'Android onPause hides background');
        const hiddenFetches = h.fetchCalls.length;
        await tick(650);
        assert.strictEqual(h.fetchCalls.length, hiddenFetches, 'no polling while Android app is paused');

        h.win.__onRemoteLifecycle(true);
        await waitFor(() => h.fetchCalls.length > hiddenFetches, 1000);
        await waitFor(() => h.el.liveBackground.hidden === false, 1000);

        // Opening the library clears background so posters/artwork are unaffected.
        h.fire('click', 'openLibraryBtn');
        assert.strictEqual(h.el.liveBackground.hidden, true);
        const libraryFetches = h.fetchCalls.length;
        await tick(650);
        assert.strictEqual(h.fetchCalls.length, libraryFetches, 'no background polling in library view');
        h.fire('click', 'libraryBackBtn');
        await waitFor(() => h.fetchCalls.length > libraryFetches, 1000);
        h.win.__onRemoteLifecycle(false);
        await tick(300);
    });

    console.log('');
    console.log(`RESULT: ${passed} passed, ${failures.length} failed`);
    if (failures.length) {
        for (const failure of failures) console.log('---\n' + failure);
    }
    // The mocked app reconnect loop keeps timers alive in Node; exit with the test result.
    process.exit(failures.length ? 1 : 0);
})();
