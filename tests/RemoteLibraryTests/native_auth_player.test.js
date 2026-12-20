/* Code-level tests for native Android Emby direct authentication and the
 * Media3/ExoPlayer in-app video player integration.
 * Run: node tests/RemoteLibraryTests/native_auth_player.test.js */
'use strict';

const assert = require('assert');
const fs = require('fs');
const path = require('path');
const vm = require('vm');
const lib = require('../../android/app/src/main/assets/www/library.js');

const ROOT = path.resolve(__dirname, '..', '..');
const read = (...parts) => fs.readFileSync(path.join(ROOT, ...parts), 'utf8');
const HTML = read('android', 'app', 'src', 'main', 'assets', 'www', 'index.html');
const LIBRARY_JS = read('android', 'app', 'src', 'main', 'assets', 'www', 'library.js');
const LIBRARY_REFRESH_JS = read('android', 'app', 'src', 'main', 'assets', 'www', 'library-refresh.js');
const LIVE_JS = read('android', 'app', 'src', 'main', 'assets', 'www', 'live-background.js');
const APP_JS = read('android', 'app', 'src', 'main', 'assets', 'www', 'app.js');
const MAIN_ACTIVITY = read('android', 'app', 'src', 'main', 'java', 'com', 'mediaremote', 'app', 'MainActivity.kt');
const AUTH_CLIENT = read('android', 'app', 'src', 'main', 'java', 'com', 'mediaremote', 'app', 'EmbyAuthClient.kt');
const PLAYER_ACTIVITY = read('android', 'app', 'src', 'main', 'java', 'com', 'mediaremote', 'app', 'PlayerActivity.kt');
const SESSION_STORE = read('android', 'app', 'src', 'main', 'java', 'com', 'mediaremote', 'app', 'EmbySessionStore.kt');
const PLAYER_LAYOUT = read('android', 'app', 'src', 'main', 'res', 'layout', 'activity_player.xml');
const MANIFEST = read('android', 'app', 'src', 'main', 'AndroidManifest.xml');
const BUILD_GRADLE = read('android', 'app', 'build.gradle.kts');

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
    dispatch(type, event) { fireOn(this, type, event); }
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

function fireOn(element, type, event) {
    const ev = Object.assign({
        preventDefault() { }, stopPropagation() { }, target: element, currentTarget: element,
        key: '', code: '', button: 0, pointerId: 1, pointerType: 'touch', clientX: 10, clientY: 10,
        originalSource: element
    }, event || {});
    for (const fn of (element.listeners[type] || []).slice()) fn(ev);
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

const tick = (ms) => new Promise(resolve => setTimeout(resolve, ms || 0));
async function waitFor(condition, timeoutMs) {
    const deadline = Date.now() + (timeoutMs || 2500);
    while (Date.now() < deadline) {
        if (condition()) return true;
        await tick(10);
    }
    return condition();
}

function boot(options) {
    options = options || {};
    const storage = options.storage || {};
    const secure = options.secure || { hasSession: false };
    const ids = parseIds();
    ids.appShell = new ElementMock('div', 'appShell');
    ids.appShell.className = 'app-shell';
    const docListeners = {};
    const winListeners = {};
    const sockets = [];
    const calls = { discover: 0, discoverEmby: 0, auth: [], embyRequests: [], probes: [], health: [], saveCalls: [], clearCache: 0 };
    let authHandler = options.authHandler || function (request) {
        return {
            ok: true, status: 200, code: '', message: '',
            server: { id: 'srv-1', name: 'Home Emby', version: '4.11.0.3', url: request.serverUrl },
            session: {
                hasSession: true, saved: true, serverUrl: request.serverUrl,
                userId: 'u1', userName: request.username, serverId: 'srv-1'
            }
        };
    };
    let embyHandler = options.embyHandler || function (method, requestPath) {
        if (method === 'GET' && requestPath === '/Users/u1') {
            return { status: 200, body: JSON.stringify({ Id: 'u1', Name: 'alice', ServerId: 'srv-1' }), error: '' };
        }
        if (method === 'GET' && requestPath.indexOf('/Views') >= 0) {
            return { status: 200, body: JSON.stringify({ Items: [], TotalRecordCount: 0 }), error: '' };
        }
        return { status: 404, body: '{}', error: '' };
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
    URLLike.createObjectURL = function () { return 'blob:auth-' + Date.now(); };
    URLLike.revokeObjectURL = function () { };
    const sandbox = {
        console, URL: URLLike, AbortController,
        setTimeout, clearTimeout, setInterval, clearInterval,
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
    sandbox.fetch = function (url, init) {
        calls.health.push({ url: url, init: init || {} });
        if (options.healthOk === false) return Promise.reject(new Error('unreachable'));
        return Promise.resolve({ ok: true, status: 200 });
    };
    sandbox.AndroidRemote = {
        setOverlayOpen() { }, getDeviceName() { return 'Test Phone'; },
        discover() {
            calls.discover++;
            const receivers = options.receivers || [];
            if (receivers.length) {
                setTimeout(() => {
                    if (sandbox.__onRemoteDiscovery) sandbox.__onRemoteDiscovery(JSON.stringify(receivers));
                }, 0);
            }
        },
        discoverEmbyServers() { calls.discoverEmby++; },
        probeEmbyServer(url, callbackId) { calls.probes.push({ url, id: callbackId }); },
        authenticateEmby(serverUrl, username, password, callbackId) {
            calls.auth.push({ serverUrl, username, password, callbackId });
            const request = { serverUrl, username, password, id: callbackId };
            setTimeout(() => {
                const response = authHandler(request);
                if (response && response.ok) {
                    secure.hasSession = true;
                    secure.serverUrl = response.session.serverUrl;
                    secure.userId = response.session.userId;
                    secure.userName = response.session.userName;
                    secure.serverId = response.session.serverId;
                }
                if (sandbox.__onEmbyAuthResult) {
                    sandbox.__onEmbyAuthResult(JSON.stringify(Object.assign({ id: callbackId }, response)));
                }
            }, options.authDelayMs || 0);
        },
        cancelEmbyAuth() { },
        getEmbySessionInfo() {
            return JSON.stringify(secure.hasSession ? {
                hasSession: true, saved: true, serverUrl: secure.serverUrl, userId: secure.userId,
                userName: secure.userName, serverId: secure.serverId
            } : { hasSession: false });
        },
        saveEmbySession(serverUrl, accessToken, userId, userName, serverId) {
            calls.saveCalls.push({ serverUrl, userId, userName, serverId });
            secure.hasSession = true; secure.serverUrl = serverUrl; secure.userId = userId;
            secure.userName = userName; secure.serverId = serverId;
            return JSON.stringify({ hasSession: true, saved: true, serverUrl, userId, userName, serverId });
        },
        clearEmbySession() { secure.hasSession = false; },
        clearEmbyImageCache() { calls.clearCache++; },
        embyRequest(method, requestPath, body, callbackId) {
            calls.embyRequests.push({ method, path: requestPath, body });
            let response;
            try { response = embyHandler(method, requestPath, body); }
            catch (e) { response = { status: 0, body: '', error: 'NETWORK_ERROR' }; }
            setTimeout(() => {
                if (sandbox.__onEmbyResponse) {
                    sandbox.__onEmbyResponse(JSON.stringify({
                        id: callbackId, status: response.status, body: response.body || '', error: response.error || ''
                    }));
                }
            }, 0);
        },
        openExternalUrl() { }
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
    sandbox.window = sandbox;
    sandbox.globalThis = sandbox;
    sandbox.self = sandbox;
    vm.createContext(sandbox);
    vm.runInContext(LIBRARY_JS, sandbox, { filename: 'library.js' });
    vm.runInContext(LIBRARY_REFRESH_JS, sandbox, { filename: 'library-refresh.js' });
    vm.runInContext(LIVE_JS, sandbox, { filename: 'live-background.js' });
    vm.runInContext(APP_JS, sandbox, { filename: 'app.js' });
    return {
        win: sandbox, el: ids, document, storage, secure, sockets, calls,
        setAuthHandler(fn) { authHandler = fn; },
        setEmbyHandler(fn) { embyHandler = fn; },
        fire(type, id, ev) { fireOn(ids[id], type, ev); },
        sendServerMessage(socket, message) {
            if (socket && socket.onmessage) socket.onmessage({ data: JSON.stringify(message) });
        },
        readyPayload(extra) {
            return Object.assign({
                type: 'ready', authMode: 'emby', token: 'remote-token-1',
                user: { id: 'u1', name: 'alice' }, commands: {},
                target: { detected: true, title: 'Emby External Launcher' },
                playback: { hasMedia: false, playbackState: 'idle' }
            }, extra || {});
        }
    };
}

function selectServerInWizard(h, server) {
    server = server || { id: 'srv-1', name: 'Home Emby', url: 'http://192.168.0.104:8096', host: '192.168.0.104', port: 8096 };
    h.win.__onEmbyServerDiscovery(JSON.stringify([server]));
    fireOn(h.el.embyServerList.children[0], 'click', {});
    const probe = h.calls.probes[h.calls.probes.length - 1];
    h.win.__onEmbyProbe(JSON.stringify({
        id: probe.id, ok: true, status: 200,
        server: { id: server.id, name: server.name, url: server.url, version: '4.11.0.3' }
    }));
    return server;
}

(async () => {
    await test('EmbySessionManager.signInDirect stores secure session without exposing token', async () => {
        let saved = null;
        const native = {
            authenticate(serverUrl, username, password) {
                assert.strictEqual(serverUrl, 'http://192.168.0.104:8096');
                assert.strictEqual(username, 'alice');
                assert.strictEqual(password, 'secret');
                saved = { serverUrl, accessToken: 'emby-secret-token', userId: 'u1', userName: 'Alice', serverId: 'srv-1' };
                return Promise.resolve({
                    ok: true, status: 200, code: '', message: 'Authenticated',
                    server: { id: 'srv-1', name: 'Home Emby', version: '4.11.0.3', url: serverUrl },
                    session: { hasSession: true, saved: true, serverUrl, userId: 'u1', userName: 'Alice', serverId: 'srv-1' }
                });
            },
            loadInfo() { return Promise.resolve({ hasSession: true, saved: true, serverUrl: 'http://192.168.0.104:8096', userId: 'u1', userName: 'Alice', serverId: 'srv-1' }); },
            save() { return Promise.resolve({ hasSession: false }); },
            clear() { return Promise.resolve(); },
            request() { return Promise.resolve({ status: 200, body: '{}', error: '' }); }
        };
        const manager = lib.createEmbySessionManager({ native });
        const result = await manager.signInDirect('http://192.168.0.104:8096', 'alice', 'secret');
        assert.strictEqual(result.ok, true);
        assert.strictEqual(manager.status(), 'active');
        assert.ok(saved);
        const snap = manager.getSnapshot();
        assert.strictEqual(snap.session.userId, 'u1');
        assert.strictEqual(snap.session.userName, 'Alice');
        assert.strictEqual(snap.session.serverId, 'srv-1');
        assert.ok(!JSON.stringify(snap).includes('emby-secret-token'), 'access token never returned to JS');
    });

    await test('signInDirect distinguishes invalid credentials, timeout, server error, TLS and network failures', async () => {
        const cases = [
            ['AUTH_FAILED', 'Invalid Emby username or password.', 'signed-out'],
            ['FORBIDDEN_USER', 'Not allowed on this server.', 'signed-out'],
            ['EMBY_TIMEOUT', 'The Emby server did not respond in time.', 'offline'],
            ['EMBY_UNAVAILABLE', 'Could not connect to the Emby server.', 'offline'],
            ['EMBY_TLS_ERROR', 'The secure HTTPS connection failed.', 'offline'],
            ['EMBY_SERVER_ERROR', 'The Emby server reported an error.', 'offline'],
            ['NOT_EMBY', 'That address did not identify as an Emby server.', 'offline']
        ];
        for (const [code, message, expectedStatus] of cases) {
            const native = {
                authenticate() { return Promise.resolve({ ok: false, code, message }); },
                loadInfo() { return Promise.resolve({ hasSession: false }); },
                save() { return Promise.resolve({ hasSession: false }); },
                clear() { return Promise.resolve(); },
                request() { return Promise.resolve({ status: 401, body: '', error: '' }); }
            };
            const manager = lib.createEmbySessionManager({ native });
            const result = await manager.signInDirect('http://192.168.0.104:8096', 'alice', 'wrong');
            assert.strictEqual(result.ok, false);
            assert.strictEqual(result.code, code);
            assert.strictEqual(result.message, message);
            assert.strictEqual(manager.status(), expectedStatus, code + ' status');
            assert.strictEqual(manager.getSnapshot().code, code);
            assert.strictEqual(manager.getSnapshot().session, null);
        }
    });

    await test('Android wizard signs in through native authenticated Emby API and closes without receiver timeout', async () => {
        const h = boot({ receivers: [{ id: 'pc-1', name: 'Test PC', host: '192.168.0.104', port: 8765 }] });
        await tick(20);
        const server = selectServerInWizard(h);
        await tick(10);
        h.el.usernameInput.value = 'alice';
        h.el.passwordInput.value = 'secret';
        h.fire('submit', 'connectForm');
        await waitFor(() => h.calls.auth.length === 1, 1000);
        assert.strictEqual(h.calls.auth[0].serverUrl, server.url);
        assert.strictEqual(h.calls.auth[0].username, 'alice');
        assert.strictEqual(h.calls.auth[0].password, 'secret');
        await waitFor(() => h.el.sheetBackdrop.hidden === true, 1500);
        const saved = JSON.parse(h.storage['mediaRemote.connection.v2']);
        assert.strictEqual(saved.embyServerUrl, server.url);
        assert.strictEqual(saved.username, 'alice');
        assert.strictEqual(saved.host, '192.168.0.104');
        assert.strictEqual(h.secure.hasSession, true);
        assert.strictEqual(h.secure.userId, 'u1');
        assert.ok(!JSON.stringify(saved).includes('secret'), 'password not persisted');
        // Receiver WS auth is a separate background link; even if it errors with
        // a timeout the Emby session stays active and the login wizard stays closed.
        await waitFor(() => h.sockets.length >= 1 && h.sockets[0].sent.some(m => m.type === 'auth'), 1500);
        h.sendServerMessage(h.sockets[0], { type: 'error', code: 'EMBY_TIMEOUT', message: 'PC cannot reach Emby in time.' });
        await tick(30);
        assert.strictEqual(h.el.sheetBackdrop.hidden, true, 'login wizard stays closed');
        assert.strictEqual(h.secure.hasSession, true, 'direct secure session preserved');
        assert.strictEqual(h.calls.saveCalls.length, 0, 'token came from native direct auth, not receiver relay');
    });

    await test('Wizard distinguishes native timeout and invalid credentials without losing server selection', async () => {
        const h = boot({ receivers: [{ id: 'pc-1', host: '192.168.0.104', port: 8765 }] });
        await tick(20);
        selectServerInWizard(h);
        await tick(10);
        h.el.usernameInput.value = 'alice';
        h.el.passwordInput.value = 'bad';
        h.setAuthHandler(() => ({ ok: false, status: 0, code: 'EMBY_TIMEOUT', message: 'The Emby server did not respond in time.' }));
        h.fire('submit', 'connectForm');
        await waitFor(() => h.el.testResult.hidden === false && /did not respond in time/i.test(h.el.testResult.textContent), 1500);
        assert.strictEqual(h.el.testResult.getAttribute('data-state'), 'error');
        assert.strictEqual(h.el.connStep3.hidden, false, 'stays on login step after timeout');
        assert.strictEqual(h.el.connectBtn.disabled, false);

        h.setAuthHandler(() => ({ ok: false, status: 401, code: 'AUTH_FAILED', message: 'Invalid Emby username or password.' }));
        h.fire('submit', 'connectForm');
        await waitFor(() => /Invalid Emby username or password/i.test(h.el.testResult.textContent), 1500);
        assert.strictEqual(h.el.connStep3.hidden, false);
        assert.strictEqual(h.secure.hasSession, false);
        assert.strictEqual(h.storage['mediaRemote.connection.v2'], undefined);
    });

    await test('Saved secure Emby session restores on restart without reopening login even with no receiver token', async () => {
        const serverUrl = 'http://192.168.0.104:8096';
        const storage = {
            'mediaRemote.connection.v2': JSON.stringify({
                host: '', port: 8765, pin: '1234', token: '', username: 'alice', authMode: 'emby',
                embyServerUrl: serverUrl, embyServerName: 'Home Emby', embyServerId: 'srv-1'
            })
        };
        const secure = { hasSession: true, serverUrl, userId: 'u1', userName: 'alice', serverId: 'srv-1' };
        const h = boot({ storage, secure });
        await waitFor(() => h.calls.embyRequests.some(r => r.method === 'GET' && r.path === '/Users/u1'), 1500);
        await tick(30);
        assert.strictEqual(h.el.sheetBackdrop.hidden, true, 'wizard stays closed for restored secure session');
        assert.ok(h.calls.embyRequests.some(r => r.path === '/Users/u1'), 'persisted session revalidated natively');
    });

    await test('Settings Refresh Emby Library triggers real scan with live progress/stages, prevents duplicates and syncs app', async () => {
        const serverUrl = 'http://192.168.0.104:8096';
        const storage = {
            'mediaRemote.connection.v2': JSON.stringify({
                host: '', port: 8765, pin: '1234', token: '', username: 'alice', authMode: 'emby',
                embyServerUrl: serverUrl, embyServerName: 'Home Emby', embyServerId: 'srv-1'
            })
        };
        const secure = { hasSession: true, serverUrl, userId: 'u1', userName: 'alice', serverId: 'srv-1' };
        let taskPolls = 0, postCount = 0, viewsCount = 0;
        const h = boot({
            storage, secure,
            embyHandler: (method, requestPath, body) => {
                if (method === 'GET' && requestPath === '/Users/u1') {
                    return { status: 200, body: JSON.stringify({ Id: 'u1', Name: 'alice', ServerId: 'srv-1' }), error: '' };
                }
                if (method === 'GET' && requestPath.indexOf('/Views') >= 0) {
                    viewsCount++;
                    return {
                        status: 200,
                        body: JSON.stringify({
                            Items: [{ Id: 'lib-movies', Name: 'Movies', Type: 'CollectionFolder', CollectionType: 'movies' }],
                            TotalRecordCount: 1
                        }), error: ''
                    };
                }
                if (method === 'GET' && requestPath === '/ScheduledTasks') {
                    taskPolls++;
                    if (taskPolls === 1) {
                        return {
                            status: 200,
                            body: JSON.stringify([{
                                Key: 'RefreshLibrary', Name: 'Scan media library', State: 'Idle',
                                LastExecutionResult: { Status: 'Completed', StartTimeUtc: '2026-12-20T10:00:00Z', EndTimeUtc: '2026-12-20T10:00:10Z' }
                            }]), error: ''
                        };
                    }
                    if (taskPolls === 2) {
                        return {
                            status: 200,
                            body: JSON.stringify([{ Key: 'RefreshLibrary', Name: 'Scan media library', State: 'Running', CurrentProgressPercentage: 40 }]),
                            error: ''
                        };
                    }
                    if (taskPolls === 3) {
                        return {
                            status: 200,
                            body: JSON.stringify([{ Key: 'RefreshLibrary', Name: 'Scan media library', State: 'Running', CurrentProgressPercentage: 80 }]),
                            error: ''
                        };
                    }
                    return {
                        status: 200,
                        body: JSON.stringify([{
                            Key: 'RefreshLibrary', Name: 'Scan media library', State: 'Idle',
                            LastExecutionResult: { Status: 'Completed', StartTimeUtc: '2026-12-20T11:00:00Z', EndTimeUtc: '2026-12-20T11:00:20Z' }
                        }]), error: ''
                    };
                }
                if (method === 'POST' && requestPath === '/Library/Refresh') {
                    postCount++;
                    return { status: 204, body: '', error: '' };
                }
                return { status: 404, body: '{}', error: '' };
            }
        });
        await waitFor(() => h.calls.embyRequests.some(r => r.method === 'GET' && r.path === '/Users/u1'), 1500);
        await tick(40);
        h.fire('click', 'settingsBtn');
        assert.strictEqual(h.el.settingsBackdrop.hidden, false);
        assert.ok(h.el.refreshEmbyLibraryBtn, 'refresh button exists');
        h.fire('click', 'refreshEmbyLibraryBtn');
        await waitFor(() => postCount === 1 && h.el.refreshEmbyLibraryBtn.disabled === true, 1000);
        assert.strictEqual(h.el.embyRefreshPanel.hidden, false);
        // Duplicate clicks while running must not issue another scan request.
        h.fire('click', 'refreshEmbyLibraryBtn');
        await tick(30);
        assert.strictEqual(postCount, 1);
        await waitFor(() => h.el.embyRefreshPercent.textContent === '40%', 2000);
        assert.strictEqual(h.el.embyRefreshPercent.hidden, false);
        assert.strictEqual(h.el.embyRefreshProgressBar.style.width, '40%');
        assert.strictEqual(h.el.embyRefreshStageScanning.getAttribute('data-state'), 'active');
        assert.ok(h.el.embyRefreshStatusText.textContent.includes('Scan media library'));
        assert.ok(h.el.embyRefreshEta.textContent.includes('Est. remaining'));
        await waitFor(() => !h.el.refreshEmbyLibraryBtn.disabled &&
            h.el.embyRefreshMessage.getAttribute('data-state') === 'success', 4000);
        assert.ok(h.el.embyRefreshMessage.textContent.includes('synchronized'));
        assert.strictEqual(h.el.embyRefreshStageScanning.getAttribute('data-state'), 'done');
        assert.strictEqual(h.el.embyRefreshStageSynchronizing.getAttribute('data-state'), 'done');
        assert.ok(h.calls.clearCache >= 1, 'native artwork cache cleared');
        assert.ok(viewsCount >= 1, 'library reloaded after scan');
        const postReq = h.calls.embyRequests.find(r => r.method === 'POST' && r.path === '/Library/Refresh');
        assert.ok(postReq && postReq.body === '{}', 'official POST /Library/Refresh sent once');
        assert.strictEqual(postCount, 1);
    });

    await test('Native Emby auth client implements reachability, correct endpoint/headers/body, validation and classification', () => {
        assert.ok(AUTH_CLIENT.includes('/System/Info/Public'), 'reachability preflight');
        assert.ok(AUTH_CLIENT.includes('/Users/AuthenticateByName'), 'documented auth endpoint');
        assert.ok(AUTH_CLIENT.includes('X-Emby-Authorization') && AUTH_CLIENT.includes('Emby Client=\\"'));
        assert.ok(AUTH_CLIENT.includes('X-Emby-Token') && AUTH_CLIENT.includes('X-Emby-Device-Id'));
        assert.ok(AUTH_CLIENT.includes('JSONObject().put("Username", user).put("Pw", password)'));
        assert.ok(AUTH_CLIENT.includes('EMBY_TIMEOUT') && AUTH_CLIENT.includes('AUTH_FAILED') &&
            AUTH_CLIENT.includes('EMBY_SERVER_ERROR') && AUTH_CLIENT.includes('EMBY_UNAVAILABLE') &&
            AUTH_CLIENT.includes('EMBY_TLS_ERROR') && AUTH_CLIENT.includes('NOT_EMBY'));
        assert.ok(AUTH_CLIENT.includes('fun cancel()') && AUTH_CLIENT.includes('connection?.disconnect()'));
        assert.ok(MAIN_ACTIVITY.includes('fun authenticateEmby') && MAIN_ACTIVITY.includes('fun cancelEmbyAuth') &&
            MAIN_ACTIVITY.includes('window.__onEmbyAuthResult'));
        assert.ok(MAIN_ACTIVITY.includes('saveEmbySessionInternal') && SESSION_STORE.includes('AES/GCM/NoPadding'));
        assert.ok(MANIFEST.includes('android:usesCleartextTraffic="true"'), 'LAN HTTP cleartext permitted');
        assert.ok(LIBRARY_JS.includes('async function signInDirect') && APP_JS.includes('function embyNativeAuthAvailable'));
        assert.ok(APP_JS.includes('window.__onEmbyAuthResult') && APP_JS.includes('cancelEmbyAuth'));
    });

    await test('In-app Media3 player is wired for direct Emby streaming, playback reporting and all controls', () => {
        assert.ok(BUILD_GRADLE.includes('androidx.media3:media3-exoplayer:1.7.1') &&
            BUILD_GRADLE.includes('media3-exoplayer-hls:1.7.1') && BUILD_GRADLE.includes('media3-ui:1.7.1'));
        assert.ok(MANIFEST.includes('android:name=".PlayerActivity"'));
        assert.ok(MAIN_ACTIVITY.includes('fun openPlayer') && MAIN_ACTIVITY.includes('PlayerActivity::class.java'));
        assert.ok(APP_JS.includes('openPlayer') && APP_JS.includes('isNativePlayableVideo'));
        for (const token of [
            'ExoPlayer', 'DefaultHttpDataSource', 'DefaultTrackSelector', 'DefaultMediaSourceFactory',
            'DefaultLoadErrorHandlingPolicy', 'TrackSelectionOverride', 'MimeTypes.APPLICATION_M3U8',
            '/Items/${encode(id)}/PlaybackInfo', '/Users/${encode(session.userId)}/Items/',
            '/Sessions/Playing', '/Sessions/Playing/Progress', '/Sessions/Playing/Stopped',
            'reportPlaybackStart', 'reportProgress', 'reportPlaybackStopped', 'setPlaybackSpeed', 'seekChapter', 'SubtitleConfiguration',
            'subtitleOffsetMs', 'toggleMute', 'toggleRotation', 'originalRequestedOrientation',
            'ActivityInfo.SCREEN_ORIENTATION_LANDSCAPE', 'ActivityInfo.SCREEN_ORIENTATION_PORTRAIT',
            'AspectRatioFrameLayout.RESIZE_MODE_FIT', 'AspectRatioFrameLayout.RESIZE_MODE_ZOOM',
            'onPlayerError', 'bufferingSpinner', 'CONTROLS_HIDE_DELAY_MS', 'hideControlsRunnable'
        ]) {
            assert.ok(PLAYER_ACTIVITY.includes(token), 'PlayerActivity missing ' + token);
        }
        for (const id of [
            'playerView', 'subtitleText', 'subtitleImage', 'bufferingSpinner', 'errorOverlay',
            'playPauseBtn', 'seekBar', 'currentTimeText', 'durationText', 'rewindBtn', 'forwardBtn',
            'volumeSeekBar', 'muteBtn', 'audioBtn', 'subtitleBtn', 'speedBtn', 'prevBtn', 'nextBtn',
            'chapterPrevBtn', 'chapterNextBtn', 'chapterText', 'rotateBtn', 'fullscreenBtn',
            'displayModeBtn', 'backBtn', 'bottomPanel'
        ]) {
            assert.ok(PLAYER_LAYOUT.includes('android:id="@+id/' + id + '"'), 'layout missing ' + id);
            assert.ok(PLAYER_ACTIVITY.includes('R.id.' + id), 'activity missing R.id.' + id);
        }
        assert.ok(!PLAYER_LAYOUT.includes('app:use_controller="true"'), 'custom glass controls replace default controller');
    });

    console.log('');
    console.log(`RESULT: ${passed} passed, ${failures.length} failed`);
    if (failures.length) {
        for (const failure of failures) console.log('---\n' + failure);
    }
    process.exit(failures.length ? 1 : 0);
})();
