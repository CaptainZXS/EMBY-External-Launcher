/* Behavioural tests for the Media Remote connection wizard in app.js.
 * Runs the real WebView scripts in a Node VM with a small DOM/WebSocket/native
 * bridge mock. No external dependencies.
 * Run: node tests/RemoteLibraryTests/connection_wizard.test.js */
'use strict';

const assert = require('assert');
const fs = require('fs');
const path = require('path');
const vm = require('vm');

const ROOT = path.resolve(__dirname, '..', '..');
const HTML = fs.readFileSync(path.join(ROOT, 'android', 'app', 'src', 'main', 'assets', 'www', 'index.html'), 'utf8');
const LIBRARY_JS = fs.readFileSync(path.join(ROOT, 'android', 'app', 'src', 'main', 'assets', 'www', 'library.js'), 'utf8');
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
    constructor(el) { this.el = el; this.set = new Set(); }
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
        this.disabled = false;
        this.checked = false;
        this.children = [];
        this.parentNode = null;
        this.attributes = {};
        this.listeners = {};
        this.classList = new ClassList(this);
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
    set className(v) {
        this.classList.set = new Set(String(v || '').split(/\s+/).filter(Boolean));
    }
    get className() { return [...this.classList.set].join(' '); }
    set innerHTML(v) {
        this._innerHTML = String(v || '');
        if (v === '') this.children = [];
    }
    get innerHTML() { return this._innerHTML; }
    appendChild(child) {
        child.parentNode = this;
        this.children.push(child);
        return child;
    }
    removeChild(child) {
        const i = this.children.indexOf(child);
        if (i >= 0) this.children.splice(i, 1);
        child.parentNode = null;
        return child;
    }
    setAttribute(name, value) {
        this.attributes[name] = String(value);
        if (name === 'hidden') this.hidden = true;
    }
    getAttribute(name) { return Object.prototype.hasOwnProperty.call(this.attributes, name) ? this.attributes[name] : null; }
    removeAttribute(name) { delete this.attributes[name]; if (name === 'hidden') this.hidden = false; }
    addEventListener(type, fn) { (this.listeners[type] || (this.listeners[type] = [])).push(fn); }
    removeEventListener(type, fn) {
        const list = this.listeners[type] || [];
        const i = list.indexOf(fn);
        if (i >= 0) list.splice(i, 1);
    }
    dispatch(type, event) { fire(this, type, event || {}); }
    focus() { }
    blur() { }
    click() { fire(this, 'click', {}); }
    querySelectorAll() { return []; }
    querySelector() { return null; }
    closest() { return null; }
    getBoundingClientRect() { return { left: 0, top: 0, width: 400, height: 300 }; }
    scrollTo() { }
    getContext() { return null; }
}

function fire(element, type, event) {
    const ev = Object.assign({
        preventDefault() { }, stopPropagation() { }, target: element, currentTarget: element,
        key: '', code: '', button: 0, pointerId: 1, pointerType: 'touch', clientX: 10, clientY: 10,
        originalSource: element
    }, event || {});
    const list = (element.listeners && element.listeners[type]) || [];
    for (const fn of list.slice()) fn(ev);
}

function parseIdsFromHtml() {
    const ids = {};
    const tagRegex = /<[^>]*\bid="([^"]+)"[^>]*>/g;
    let match;
    while ((match = tagRegex.exec(HTML)) !== null) {
        const tag = match[0];
        const id = match[1];
        const tagNameMatch = /^<([a-zA-Z0-9-]+)/.exec(tag);
        const el = new ElementMock(tagNameMatch ? tagNameMatch[1] : 'div', id);
        el.hidden = /\shidden(?:\s|>|=)/.test(tag);
        ids[id] = el;
    }
    return ids;
}

const tick = (ms) => new Promise(resolve => setTimeout(resolve, ms || 0));
async function waitFor(condition, timeoutMs) {
    const deadline = Date.now() + (timeoutMs || 2000);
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
    const receiverList = options.receivers || [{ id: 'pc-1', name: 'Test PC', host: '192.168.0.104', port: 8765 }];
    const ids = parseIdsFromHtml();
    ids.appShell = new ElementMock('div', 'appShell');
    ids.appShell.className = 'app-shell';
    const docListeners = {};
    const winListeners = {};
    const sockets = [];
    const calls = {
        discoverReceivers: 0, discoverEmby: 0, probes: [], embyRequests: [], saveCalls: [],
        clearCalls: 0, openedUrls: [], logoutCalls: 0
    };
    const document = {
        readyState: 'complete',
        body: new ElementMock('body', ''),
        getElementById(id) { return ids[id] || null; },
        querySelector(sel) {
            if (sel === '.app-shell') return ids.appShell;
            return null;
        },
        querySelectorAll() { return []; },
        createElement(tag) { return new ElementMock(tag, ''); },
        createElementNS(ns, tag) { return new ElementMock(tag, ''); },
        addEventListener(type, fn) { (docListeners[type] || (docListeners[type] = [])).push(fn); }
    };
    const sandbox = {
        console,
        URL,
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
    let embyHandler = options.embyHandler || function (method, requestPath) {
        if (method === 'GET' && requestPath === '/Users/u1') {
            return { status: 200, body: JSON.stringify({ Id: 'u1', Name: 'alice', ServerId: 'srv-1' }), error: '' };
        }
        if (method === 'GET' && requestPath.indexOf('/Views') >= 0) {
            return { status: 200, body: JSON.stringify({ Items: [], TotalRecordCount: 0 }), error: '' };
        }
        return { status: 404, body: '{}', error: '' };
    };
    sandbox.AndroidRemote = {
        setOverlayOpen() { },
        getDeviceName() { return 'Test Phone'; },
        discover() {
            calls.discoverReceivers++;
            setTimeout(() => {
                if (sandbox.__onRemoteDiscovery) sandbox.__onRemoteDiscovery(JSON.stringify(receiverList));
            }, 0);
        },
        discoverEmbyServers() { calls.discoverEmby++; },
        probeEmbyServer(url, callbackId) { calls.probes.push({ url: url, id: callbackId }); },
        getEmbySessionInfo() {
            return JSON.stringify(secure.hasSession
                ? {
                    hasSession: true, saved: true, serverUrl: secure.serverUrl, userId: secure.userId,
                    userName: secure.userName, serverId: secure.serverId
                }
                : { hasSession: false });
        },
        saveEmbySession(serverUrl, accessToken, userId, userName, serverId) {
            calls.saveCalls.push({ serverUrl, accessToken, userId, userName, serverId });
            secure.hasSession = true;
            secure.serverUrl = serverUrl;
            secure.accessToken = accessToken;
            secure.userId = userId;
            secure.userName = userName;
            secure.serverId = serverId;
            return JSON.stringify({
                hasSession: true, saved: true, serverUrl, userId, userName, serverId
            });
        },
        clearEmbySession() {
            calls.clearCalls++;
            secure.hasSession = false;
            secure.accessToken = '';
        },
        openExternalUrl(url) { calls.openedUrls.push(url); },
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
        }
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
            if (handler && !this._detached) setTimeout(() => handler({ code: 1000 }), 0);
        }
    };
    sandbox.window = sandbox;
    sandbox.globalThis = sandbox;
    sandbox.self = sandbox;
    vm.createContext(sandbox);
    vm.runInContext(LIBRARY_JS, sandbox, { filename: 'library.js' });
    vm.runInContext(APP_JS, sandbox, { filename: 'app.js' });
    return {
        win: sandbox,
        el: ids,
        document,
        storage,
        secure,
        sockets,
        calls,
        setEmbyHandler(fn) { embyHandler = fn; },
        fire(type, id, ev) { fire(ids[id], type, ev); },
        sendServerMessage(socket, message) {
            if (socket && socket.onmessage) socket.onmessage({ data: JSON.stringify(message) });
        },
        readyPayload(extra) {
            return Object.assign({
                type: 'ready', authMode: 'emby', token: 'remote-token-1',
                user: { id: 'u1', name: 'alice' },
                commands: {}, target: { detected: true, title: 'Emby External Launcher' },
                playback: { hasMedia: false, playbackState: 'idle' }
            }, extra || {});
        }
    };
}

function lastSocket(h) {
    return h.sockets[h.sockets.length - 1];
}

function discoverOneServer(h, server) {
    server = server || { id: 'srv-1', name: 'Home Emby', url: 'http://192.168.0.104:8096', host: '192.168.0.104', port: 8096 };
    h.win.__onEmbyServerDiscovery(JSON.stringify([server]));
    return server;
}

function probeOk(h, server) {
    const probe = h.calls.probes[h.calls.probes.length - 1];
    h.win.__onEmbyProbe(JSON.stringify({
        id: probe.id, ok: true, status: 200,
        server: { id: server.id, name: server.name, url: server.url, version: '4.8.0.0' }
    }));
}

(async () => {
    await test('Discovery step lists real discovered Emby servers and selecting one validates then opens login', async () => {
        const h = boot();
        await tick(30);
        assert.strictEqual(h.el.sheetBackdrop.hidden, false, 'wizard should open');
        assert.strictEqual(h.el.connStep1.hidden, false);
        assert.strictEqual(h.el.connStep2.hidden, true);
        assert.strictEqual(h.el.connStep3.hidden, true);
        assert.ok(h.calls.discoverEmby >= 1, 'Emby UDP discovery should start automatically');
        assert.ok(h.calls.discoverReceivers >= 1, 'receiver auto-discovery should run in background');
        assert.strictEqual(h.el.connStep1PrevBtn.textContent, ''); // text is in markup
        assert.strictEqual(h.el.connStep1PrevBtn.disabled, false);
        const server = discoverOneServer(h);
        await tick(10);
        assert.strictEqual(h.el.embyServerList.children.length, 1);
        assert.strictEqual(h.el.embyDiscoveryStatus.getAttribute('data-state'), 'found');
        const card = h.el.embyServerList.children[0];
        assert.ok(card.children[1].children[0].textContent.includes('Home Emby'));
        fire(card, 'click', {});
        await tick(5);
        assert.strictEqual(h.calls.probes.length, 1);
        assert.strictEqual(h.calls.probes[0].url, server.url);
        probeOk(h, server);
        await tick(10);
        assert.strictEqual(h.el.connStep1.hidden, true);
        assert.strictEqual(h.el.connStep3.hidden, false);
        assert.strictEqual(h.el.connServerName.textContent, 'Home Emby');
        assert.strictEqual(h.el.connServerUrl.textContent, server.url);
        assert.strictEqual(h.el.sheetTitle.textContent, 'Sign in to Emby');
    });

    await test('Manual Skip path validates address, shows errors, allows Previous, and proceeds to login', async () => {
        const h = boot();
        await tick(20);
        h.fire('click', 'connSkipBtn');
        assert.strictEqual(h.el.connStep1.hidden, true);
        assert.strictEqual(h.el.connStep2.hidden, false);
        h.el.manualServerInput.value = '192.168.0.104:8096';
        h.fire('click', 'manualConnectBtn');
        await tick(5);
        assert.strictEqual(h.calls.probes[h.calls.probes.length - 1].url, 'http://192.168.0.104:8096');
        let probe = h.calls.probes[h.calls.probes.length - 1];
        h.win.__onEmbyProbe(JSON.stringify({ id: probe.id, ok: false, status: 0, error: 'NETWORK_ERROR' }));
        await tick(10);
        assert.strictEqual(h.el.manualServerError.hidden, false);
        assert.ok(h.el.manualServerError.textContent.includes('Could not reach the Emby server'));
        assert.strictEqual(h.el.connStep2.hidden, false, 'must stay on manual step after validation failure');
        h.el.manualServerInput.value = 'http://192.168.0.104:8096';
        h.fire('click', 'manualConnectBtn');
        await tick(5);
        probe = h.calls.probes[h.calls.probes.length - 1];
        h.win.__onEmbyProbe(JSON.stringify({
            id: probe.id, ok: true, status: 200,
            server: { id: 'srv-1', name: 'Home Emby', url: 'http://192.168.0.104:8096', version: '4.8.0.0' }
        }));
        await tick(10);
        assert.strictEqual(h.el.connStep3.hidden, false);
        assert.strictEqual(h.el.connServerName.textContent, 'Home Emby');
        h.fire('click', 'connStep3PrevBtn');
        assert.strictEqual(h.el.connStep2.hidden, false, 'Previous from login goes back to manual address');
        h.fire('click', 'connStep2PrevBtn');
        assert.strictEqual(h.el.connStep1.hidden, false, 'Previous from manual goes back to discovery');
        h.fire('click', 'connStep1PrevBtn');
        assert.strictEqual(h.el.sheetBackdrop.classList.contains('is-open'), false);
    });

    await test('Login authenticates against the selected Emby server, saves server config and secure session', async () => {
        const h = boot();
        await tick(20);
        const server = discoverOneServer(h);
        await tick(5);
        fire(h.el.embyServerList.children[0], 'click', {});
        await tick(5);
        probeOk(h, server);
        await tick(10);
        h.el.usernameInput.value = 'alice';
        h.el.passwordInput.value = 'secret';
        h.fire('submit', 'connectForm');
        await tick(10);
        const ws = lastSocket(h);
        assert.ok(ws && ws.url === 'ws://192.168.0.104:8765/ws', 'connects to discovered receiver');
        const auth = ws.sent.find(m => m.type === 'auth');
        assert.ok(auth, 'auth message sent');
        assert.strictEqual(auth.username, 'alice');
        assert.strictEqual(auth.password, 'secret');
        assert.strictEqual(auth.serverUrl, server.url, 'selected Emby server URL is sent to the existing auth backend');
        h.sendServerMessage(ws, h.readyPayload({
            token: 'remote-token-1',
            emby: {
                serverUrl: server.url, accessToken: 'emby-secret-token',
                userId: 'u1', userName: 'alice', serverId: 'srv-1'
            }
        }));
        await waitFor(() => h.secure.hasSession === true && h.el.sheetBackdrop.hidden === true, 2500);
        assert.strictEqual(h.secure.accessToken, 'emby-secret-token');
        assert.strictEqual(h.secure.serverUrl, server.url);
        assert.ok(h.calls.saveCalls.length === 1);
        assert.ok(h.calls.embyRequests.some(r => r.method === 'GET' && r.path === '/Users/u1'), 'session validated against Emby server');
        const savedText = h.storage['mediaRemote.connection.v2'];
        assert.ok(savedText, 'connection config persisted');
        const saved = JSON.parse(savedText);
        assert.strictEqual(saved.token, 'remote-token-1');
        assert.strictEqual(saved.authMode, 'token');
        assert.strictEqual(saved.embyServerUrl, server.url);
        assert.strictEqual(saved.embyServerName, 'Home Emby');
        assert.strictEqual(saved.embyServerId, 'srv-1');
        assert.strictEqual(saved.username, 'alice');
        assert.ok(!savedText.includes('secret'), 'password and Emby token must not be stored in localStorage');
        assert.ok(!savedText.includes('emby-secret-token'), 'Emby access token stays in secure native storage');
    });

    await test('Persistent connection restores server session on restart without asking credentials', async () => {
        const storage = {};
        const secure = { hasSession: false };
        const first = boot({ storage, secure });
        await tick(20);
        const server = discoverOneServer(first);
        await tick(5);
        fire(first.el.embyServerList.children[0], 'click', {});
        await tick(5);
        probeOk(first, server);
        await tick(10);
        first.el.usernameInput.value = 'alice';
        first.el.passwordInput.value = 'secret';
        first.fire('submit', 'connectForm');
        await tick(10);
        first.sendServerMessage(lastSocket(first), first.readyPayload({
            emby: {
                serverUrl: server.url, accessToken: 'emby-secret-token',
                userId: 'u1', userName: 'alice', serverId: 'srv-1'
            }
        }));
        await waitFor(() => secondReady(first), 2500);
        function secondReady() { return secure.hasSession === true && first.el.sheetBackdrop.hidden === true; }

        // Restart with the same localStorage and native secure session store.
        const restarted = boot({ storage, secure });
        await waitFor(() => restarted.sockets.length > 0 && restarted.sockets[0].sent.length > 0, 1500);
        await waitFor(() => restarted.calls.embyRequests.some(r => r.path === '/Users/u1'), 1500);
        const ws = restarted.sockets[0];
        const auth = ws.sent.find(m => m.type === 'auth');
        assert.ok(auth && auth.type === 'auth' && auth.token === 'remote-token-1' && !auth.password,
            'restart reconnects using the saved remote token without credentials');
        assert.strictEqual(restarted.calls.discoverEmby, 0, 'restart must not show discovery/login wizard');
        assert.strictEqual(restarted.el.sheetBackdrop.hidden, true, 'connection page stays closed after restart');
        assert.strictEqual(restarted.el.sheetBackdrop.classList.contains('is-open'), false);
        restarted.sendServerMessage(ws, restarted.readyPayload({ authMode: 'token' }));
        await tick(30);
        assert.strictEqual(restarted.el.sheetBackdrop.hidden, true);
        assert.ok(restarted.calls.embyRequests.some(r => r.path === '/Users/u1'),
            'secure Emby session is restored and validated on restart');
    });

    await test('Expired Emby session opens login step with clear error; sign-in restores session', async () => {
        const serverUrl = 'http://192.168.0.104:8096';
        const storage = {
            'mediaRemote.connection.v2': JSON.stringify({
                host: '192.168.0.104', port: 8765, pin: '1234', token: 'remote-token-1',
                username: 'alice', authMode: 'token', embyServerUrl: serverUrl,
                embyServerName: 'Home Emby', embyServerId: 'srv-1'
            })
        };
        const secure = {
            hasSession: true, serverUrl, accessToken: 'expired-token',
            userId: 'u1', userName: 'alice', serverId: 'srv-1'
        };
        const h = boot({
            storage, secure,
            embyHandler: (method, requestPath) => {
                if (method === 'GET' && requestPath === '/Users/u1') {
                    return secure.accessToken === 'expired-token'
                        ? { status: 401, body: '', error: '' }
                        : { status: 200, body: JSON.stringify({ Id: 'u1', Name: 'alice', ServerId: 'srv-1' }), error: '' };
                }
                return { status: 404, body: '{}', error: '' };
            }
        });
        await waitFor(() => h.el.sheetBackdrop.hidden === false && h.el.connStep3.hidden === false, 2000);
        assert.strictEqual(h.el.connStep3.hidden, false, 'expired session opens login step');
        assert.strictEqual(h.el.sheetTitle.textContent, 'Sign in to Emby');
        assert.ok(h.el.testResult.hidden === false && h.el.testResult.textContent.toLowerCase().includes('expired'),
            h.el.testResult.textContent);
        assert.ok(h.calls.clearCalls >= 1, 'expired token removed from secure storage');
        // Enter credentials again and receive a fresh session from the backend.
        await waitFor(() => h.sockets.length > 0 && h.sockets[0].sent.some(m => m.type === 'auth'), 1000);
        h.el.usernameInput.value = 'alice';
        h.el.passwordInput.value = 'secret';
        const socketsBefore = h.sockets.length;
        h.fire('submit', 'connectForm');
        await waitFor(() => h.sockets.length > socketsBefore &&
            lastSocket(h).sent.some(m => m.type === 'auth' && m.username === 'alice' && m.password === 'secret'), 1500);
        const ws = lastSocket(h);
        const auth = ws.sent.find(m => m.type === 'auth');
        assert.strictEqual(auth.serverUrl, serverUrl);
        h.sendServerMessage(ws, h.readyPayload({
            token: 'remote-token-new',
            emby: {
                serverUrl, accessToken: 'fresh-token',
                userId: 'u1', userName: 'alice', serverId: 'srv-1'
            }
        }));
        await waitFor(() => h.secure.accessToken === 'fresh-token', 2000);
        assert.strictEqual(h.secure.accessToken, 'fresh-token');
    });

    console.log('');
    console.log(`RESULT: ${passed} passed, ${failures.length} failed`);
    if (failures.length) {
        for (const failure of failures) console.log('---\n' + failure);
        process.exitCode = 1;
    }
})();
