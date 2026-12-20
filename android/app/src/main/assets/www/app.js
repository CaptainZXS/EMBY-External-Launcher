/* Media Remote — WebView remote UI logic.
 *
 * The UI is deliberately framework-free: it opens one WebSocket to the Windows
 * key-injection receiver, authenticates with the pairing PIN, sends whitelisted
 * command IDs and renders the receiver's result. The actual key bindings live in
 * receiver/src/commands.js; the receiver sends their display names on connect so
 * the hints here follow any future remapping automatically.
 */
(function () {
    'use strict';

    var STORAGE_KEY = 'mediaRemote.connection.v2';
    var LEGACY_STORAGE_KEY = 'mediaRemote.connection.v1';
    var DEFAULT_PORT = 8765;
    var DEFAULT_PIN = '1234';
    var DISCOVERY_TIMEOUT_MS = 4500;
    var CONNECT_TIMEOUT_MS = 7500;
    var COMMAND_TIMEOUT_MS = 5000;
    var REPEAT_DELAY_MS = 420;
    var REPEAT_INTERVAL_MS = 150;
    var MAX_PENDING = 24;
    var RETRY_BASE_MS = 750;
    var RETRY_MAX_MS = 8000;

    // UI-side metadata only (labels, fallback hints, toast text). No key codes here.
    // The receiver is the single source of truth for actual keyboard shortcuts.
    var COMMAND_META = {
        'nav.back': { label: 'Back', hint: 'Alt+Left' },
        'nav.home': { label: 'Home', hint: 'Home' },
        'nav.forward': { label: 'Forward', hint: 'Alt+Right' },
        'play.previous': { label: 'Previous', hint: 'Ctrl+B' },
        'play.toggle': { label: 'Play / Pause', hint: 'Space' },
        'play.next': { label: 'Next', hint: 'Ctrl+F' },
        'play.rewind': { label: 'Rewind', hint: 'Shift+Left' },
        'play.stop': { label: 'Stop', hint: 'Ctrl+Shift+S' },
        'play.fastForward': { label: 'Fast-forward', hint: 'Shift+Right' },
        'volume.down': { label: 'Volume down', hint: 'F9' },
        'volume.mute': { label: 'Mute', hint: 'F8' },
        'volume.up': { label: 'Volume up', hint: 'F10' },
        'play.audio': { label: 'Next audio track', hint: 'Ctrl + Shift + A' },
        'play.subtitle': { label: 'Toggle subtitles', hint: 'Ctrl + U' },
        'chapter.previous': { label: 'Previous chapter', hint: 'Ctrl + PageUp' },
        'chapter.next': { label: 'Next chapter', hint: 'Ctrl + PageDown' },
        'play.fullscreen': { label: 'Fullscreen', hint: 'F' },
        'play.selected': { label: 'Play selected', hint: 'Ctrl+Shift+P' },
        'nav.scrollUp': { label: 'Scroll up', hint: 'PageUp' },
        'nav.scrollDown': { label: 'Scroll down', hint: 'PageDown' },
        'nav.end': { label: 'End of list', hint: 'End' }
    };

    var ERROR_TEXT = {
        TARGET_NOT_FOUND: 'No active playback was found on the PC.',
        FOCUS_FAILED: 'Could not bring the launcher forward - open it on the PC, then retry.',
        QUEUE_BUSY: 'Too many commands at once - slow down.',
        RATE_LIMITED: 'Too many attempts - wait a moment.',
        AUTH_REQUIRED: 'Sign in required - open connection settings.',
        AUTH_FAILED: 'Sign-in failed - check your Emby username and password.',
        AUTH_EXPIRED: 'Session expired - sign in with your Emby account again.',
        FORBIDDEN_USER: 'This Emby account is not authorized to control this PC.',
        EMBY_UNAVAILABLE: 'The PC cannot reach its Emby server right now.',
        EMBY_NOT_CONFIGURED: 'Emby is not configured in the launcher on your PC yet.',
        NO_PLAYBACK: 'Nothing is playing on the PC.',
        NOT_SEEKABLE: 'This media cannot be seeked.',
        NO_CHAPTERS: 'No chapter is available for that direction.',
        NO_ADJACENT_MEDIA: 'No previous/next item is available.',
        NO_SELECTION: 'Open an item details page on the PC first.',
        UNSUPPORTED: 'That control is not supported by the launcher.',
        NO_BINDING: 'No key is assigned to that action in Windows Settings > Remote Controls.',
        INJECTION_FAILED: 'Windows rejected the input. Try again.',
        UNKNOWN_COMMAND: 'That control is not enabled on the receiver.',
        BAD_REQUEST: 'The receiver could not read that command.'
    };

    var state = {
        config: loadConfig(),
        ws: null,
        wsState: 'offline', // offline | connecting | connected
        authenticated: false,
        manualDisconnect: false,
        authFailed: false,
        authError: '',
        pendingAuthMode: '',
        password: '',
        formConnecting: false,
        reconnectTimer: null,
        reconnectAttempt: 0,
        connectTimeout: null,
        pending: new Map(),
        sequence: 0,
        target: null,
        playback: null,
        receiverCommands: null,
        receiverVersion: '',
        lastConnectError: '',
        sheetOpen: false,
        sheetHideTimer: null,
        overlayOpen: false,
        toastTimer: null,
        testTimer: null,
        statusSpinnerTimer: null,
        statusRequested: false,
        lastErrorCode: '',
        lastErrorAt: 0,
        discoveredServers: [],
        discovering: false,
        discoveryTimer: null,
        touchpad: {
            open: false,
            pointers: new Map(),
            activeId: null,
            startX: 0,
            startY: 0,
            lastX: 0,
            lastY: 0,
            moved: false,
            downAt: 0,
            dragActive: false,
            longPressTimer: null,
            pendingTapTimer: null,
            lastTapAt: 0,
            lastTapX: 0,
            lastTapY: 0,
            accumX: 0,
            accumY: 0,
            rafId: 0,
            wheelAccum: 0,
            scrollLastY: null,
            mouseSequence: 0
        }
    };

    var el = {};

    // ---------------------------------------------------------------------
    // Config + address parsing
    // ---------------------------------------------------------------------

    function loadConfig() {
        var fallback = { host: '', port: DEFAULT_PORT, pin: DEFAULT_PIN, token: '', username: '', authMode: 'emby' };
        try {
            var raw = window.localStorage.getItem(STORAGE_KEY);
            var legacy = false;
            if (!raw) {
                raw = window.localStorage.getItem(LEGACY_STORAGE_KEY);
                legacy = !!raw;
            }
            if (!raw) return fallback;
            var parsed = JSON.parse(raw);
            if (!parsed || typeof parsed !== 'object') return fallback;
            var host = typeof parsed.host === 'string' ? parsed.host.trim() : '';
            var port = Number(parsed.port);
            if (!isFinite(port) || port < 1 || port > 65535) port = DEFAULT_PORT;
            var pin = typeof parsed.pin === 'string' && parsed.pin.length > 0 ? parsed.pin : DEFAULT_PIN;
            var token = typeof parsed.token === 'string' ? parsed.token : '';
            var username = typeof parsed.username === 'string' ? parsed.username : '';
            var authMode = typeof parsed.authMode === 'string' ? parsed.authMode : '';
            if (!authMode) authMode = legacy && host ? 'pin' : (token ? 'token' : 'emby');
            if (authMode === 'token' && !token) authMode = 'emby';
            if (!host) {
                return { host: '', port: Math.floor(port), pin: pin, token: token, username: username, authMode: authMode };
            }
            return { host: host, port: Math.floor(port), pin: pin, token: token, username: username, authMode: authMode };
        } catch (e) {
            return fallback;
        }
    }

    function persistConfig() {
        try {
            window.localStorage.setItem(STORAGE_KEY, JSON.stringify({
                host: state.config.host || '',
                port: state.config.port || DEFAULT_PORT,
                pin: state.config.pin || DEFAULT_PIN,
                token: state.config.token || '',
                username: state.config.username || '',
                authMode: state.config.authMode || 'emby'
            }));
        } catch (e) {
            // Storage may be unavailable in a locked-down WebView; the session still works.
        }
    }

    function formatHostForUrl(host) {
        if (!host) return '';
        if (host.indexOf(':') !== -1 && host.charAt(0) !== '[') {
            return '[' + host + ']';
        }
        return host;
    }

    function formatAddress(cfg) {
        if (!cfg || !cfg.host) return '';
        return formatHostForUrl(cfg.host) + ':' + cfg.port;
    }

    function parseConnectionInput(rawHost, rawPort, rawPin) {
        var host = String(rawHost == null ? '' : rawHost).trim();
        var portText = String(rawPort == null ? '' : rawPort).trim();
        var pin = String(rawPin == null ? '' : rawPin).trim();

        if (!host) {
            return { ok: false, field: 'host', message: 'Enter your PC\'s LAN address, for example 192.168.0.110.' };
        }

        // Accept a pasted full URL such as http://192.168.0.110:8765 as well as host:port.
        if (/^[a-z][a-z0-9+.-]*:\/\//i.test(host)) {
            var parsedUrl;
            try {
                parsedUrl = new URL(host);
            } catch (e) {
                return { ok: false, field: 'host', message: 'That address is not valid. Use an address like 192.168.0.110.' };
            }
            if (parsedUrl.protocol !== 'http:' && parsedUrl.protocol !== 'https:' &&
                parsedUrl.protocol !== 'ws:' && parsedUrl.protocol !== 'wss:') {
                return { ok: false, field: 'host', message: 'Use the receiver\'s http:// LAN address, not another link type.' };
            }
            if (!parsedUrl.hostname) {
                return { ok: false, field: 'host', message: 'The address is missing a PC name or IP.' };
            }
            host = parsedUrl.hostname;
            if (parsedUrl.port) portText = parsedUrl.port;
        } else {
            // Allow pasted "host:port", keeping bare IPv6 addresses intact.
            host = host.replace(/\/.*$/, '');
            if (host.charAt(0) === '[') {
                var bracketMatch = host.match(/^\[([^\]]+)\](?::(\d{1,5}))?$/);
                if (!bracketMatch) {
                    return { ok: false, field: 'host', message: 'That IPv6 address is not valid.' };
                }
                host = bracketMatch[1];
                if (bracketMatch[2]) portText = bracketMatch[2];
            } else if ((host.match(/:/g) || []).length === 1) {
                var colon = host.lastIndexOf(':');
                var afterColon = host.slice(colon + 1);
                if (/^\d{1,5}$/.test(afterColon)) {
                    host = host.slice(0, colon);
                    portText = afterColon;
                } else {
                    return { ok: false, field: 'host', message: 'Use only the PC address here; put the port in the Port field.' };
                }
            }
        }

        host = host.replace(/^\[|\]$/g, '').trim();

        if (!host || /[\s/@?#[\]\\]/.test(host)) {
            return { ok: false, field: 'host', message: 'Enter a LAN IP or hostname, for example 192.168.0.110.' };
        }
        if (!/^[A-Za-z0-9.:_-]+$/.test(host) || /^[.:-]+$/.test(host)) {
            return { ok: false, field: 'host', message: 'That PC address contains unsupported characters.' };
        }

        var port = Number(portText || DEFAULT_PORT);
        if (!isFinite(port) || Math.floor(port) !== port || port < 1 || port > 65535) {
            return { ok: false, field: 'port', message: 'Enter a port between 1 and 65535 (default 8765).' };
        }

        if (!pin) {
            return { ok: false, field: 'pin', message: 'Enter the pairing PIN shown by the receiver. The default is 1234.' };
        }
        if (pin.length > 64) {
            return { ok: false, field: 'pin', message: 'The PIN is too long.' };
        }

        return { ok: true, config: { host: host, port: port, pin: pin } };
    }

    // ---------------------------------------------------------------------
    // Connection lifecycle
    // ---------------------------------------------------------------------

    function socketUrl(cfg) {
        return 'ws://' + formatHostForUrl(cfg.host) + ':' + cfg.port + '/ws';
    }

    function healthUrl(cfg) {
        return 'http://' + formatHostForUrl(cfg.host) + ':' + cfg.port + '/api/health';
    }

    function isConnected() {
        return state.wsState === 'connected' && state.authenticated === true &&
            state.ws !== null && state.ws.readyState === 1;
    }

    function clearTimer(timer) {
        if (timer !== null && timer !== undefined) {
            window.clearTimeout(timer);
        }
        return null;
    }

    function clearConnectTimeout() {
        state.connectTimeout = clearTimer(state.connectTimeout);
    }

    function clearPending() {
        state.pending.forEach(function (pending) {
            window.clearTimeout(pending.timeout);
        });
        state.pending.clear();
    }

    function deviceName() {
        try {
            if (window.AndroidRemote && typeof window.AndroidRemote.getDeviceName === 'function') {
                var name = window.AndroidRemote.getDeviceName();
                if (name) return String(name).slice(0, 120);
            }
        } catch (e) { /* ignore */ }
        return 'Android WebView';
    }

    function connect(options) {
        options = options || {};
        var cfg = state.config;

        if (!cfg || !cfg.host) {
            updateUI();
            return;
        }

        var mode = options.useLegacyPin ? 'pin' :
            options.forceEmby ? 'emby' : (cfg.authMode || 'emby');
        if (mode === 'token' && !cfg.token) mode = 'emby';
        if (mode === 'emby' && (!cfg.username || !(state.password || options.password))) {
            openSheet();
            return;
        }
        state.pendingAuthMode = mode;

        if (state.reconnectTimer) {
            state.reconnectTimer = clearTimer(state.reconnectTimer);
        }
        clearConnectTimeout();

        if (options.reset) {
            state.authFailed = false;
            state.manualDisconnect = false;
            state.reconnectAttempt = 0;
            state.lastConnectError = '';
        }

        // Detach any previous socket so its callbacks cannot affect this attempt.
        var previous = state.ws;
        if (previous) {
            state.ws = null;
            previous.onopen = null;
            previous.onmessage = null;
            previous.onerror = null;
            previous.onclose = null;
            try {
                previous.close();
            } catch (e) {
                // Already closed.
            }
        }

        clearPending();
        state.authenticated = false;
        state.target = null;
        state.wsState = 'connecting';
        state.statusRequested = false;
        state.lastErrorCode = '';
        updateUI();

        var ws;
        try {
            ws = new WebSocket(socketUrl(cfg));
        } catch (e) {
            state.wsState = 'offline';
            state.lastConnectError = 'Invalid PC address';
            if (state.formConnecting) {
                setFormBusy(false);
                showTestResult('error', 'The receiver address is not valid. Check the PC address and port.');
            }
            updateUI();
            scheduleReconnect();
            return;
        }

        state.ws = ws;

        state.connectTimeout = window.setTimeout(function () {
            if (state.ws !== ws || state.authenticated) return;
            state.lastConnectError = 'Connection timed out';
            if (state.formConnecting) {
                setFormBusy(false);
                showTestResult('error', 'Connection timed out. Check that the receiver is running and both devices are on the same Wi-Fi.');
            }
            try {
                ws.close();
            } catch (e) {
                // Already closed.
            }
        }, CONNECT_TIMEOUT_MS);

        ws.onopen = function () {
            if (state.ws !== ws) return;
            try {
                var authMessage;
                if (mode === 'pin') {
                    authMessage = {
                        type: 'auth',
                        pin: cfg.pin,
                        client: 'android-webview',
                        version: '1.0.0',
                        deviceName: deviceName()
                    };
                } else if (mode === 'token') {
                    authMessage = {
                        type: 'auth',
                        token: cfg.token,
                        client: 'android-webview',
                        version: '1.0.0',
                        deviceName: deviceName()
                    };
                } else {
                    authMessage = {
                        type: 'auth',
                        username: cfg.username,
                        password: state.password || options.password || '',
                        client: 'android-webview',
                        version: '1.0.0',
                        deviceName: deviceName()
                    };
                }
                ws.send(JSON.stringify(authMessage));
            } catch (e) {
                try { ws.close(); } catch (closeError) { /* ignore */ }
            }
        };

        ws.onmessage = function (event) {
            if (state.ws !== ws) return;
            var message;
            try {
                message = JSON.parse(String(event.data));
            } catch (e) {
                return;
            }
            if (!message || typeof message !== 'object') return;
            handleMessage(message, ws);
        };

        ws.onerror = function () {
            if (state.ws !== ws) return;
            state.lastConnectError = 'PC unreachable';
        };

        ws.onclose = function (event) {
            if (state.ws !== ws) return;
            handleSocketClose(event);
        };
    }

    function handleSocketClose(event) {
        clearConnectTimeout();
        state.ws = null;
        state.authenticated = false;
        state.target = null;
        clearPending();
        stopStatusSpinner();
        handleTouchpadDisconnected();

        if (state.authFailed) {
            state.wsState = 'error';
            state.manualDisconnect = true;
            state.lastConnectError = state.authError || 'Authentication failed';
            state.pendingAuthMode = '';
        } else {
            state.wsState = 'offline';
            if (!state.lastConnectError) state.lastConnectError = 'PC unreachable';
        }

        if (state.formConnecting) {
            setFormBusy(false);
            if (!state.authFailed) {
                showTestResult('error', 'Could not connect. Check that Emby External Launcher is running on your PC and both devices are on the same Wi-Fi.');
            }
        }

        if (!state.manualDisconnect && !state.authFailed) {
            scheduleReconnect();
        }
        updateUI();
    }

    function scheduleReconnect() {
        if (state.manualDisconnect || state.authFailed || !state.config.host) return;
        if (state.reconnectTimer) return;

        var exponent = Math.min(state.reconnectAttempt, 4);
        var base = Math.min(RETRY_MAX_MS, RETRY_BASE_MS * Math.pow(2, exponent));
        var delay = Math.round(base + Math.random() * 250);
        state.reconnectAttempt = Math.min(state.reconnectAttempt + 1, 6);
        state.reconnectTimer = window.setTimeout(function () {
            state.reconnectTimer = null;
            connect();
        }, delay);
        updateUI();
    }

    function reconnectNow() {
        if (!state.config.host) {
            openSheet();
            return;
        }
        if (state.authFailed) {
            openSheet();
            return;
        }
        state.manualDisconnect = false;
        state.lastConnectError = '';
        state.reconnectAttempt = 0;
        if (state.reconnectTimer) state.reconnectTimer = clearTimer(state.reconnectTimer);
        connect({ reset: true });
    }

    function disconnect(showFeedback) {
        state.manualDisconnect = true;
        state.authFailed = false;
        state.formConnecting = false;
        state.reconnectAttempt = 0;
        state.lastConnectError = '';
        if (state.reconnectTimer) state.reconnectTimer = clearTimer(state.reconnectTimer);
        clearConnectTimeout();
        clearPending();

        var ws = state.ws;
        if (ws) {
            state.ws = null;
            ws.onopen = null;
            ws.onmessage = null;
            ws.onerror = null;
            ws.onclose = null;
            try {
                ws.close(1000, 'client disconnect');
            } catch (e) {
                // Already closed.
            }
        }

        state.authenticated = false;
        state.wsState = 'offline';
        state.target = null;
        state.playback = null;
        state.password = '';
        handleTouchpadDisconnected();
        setFormBusy(false);
        stopStatusSpinner();
        updateUI();

        if (showFeedback) {
            showToast('Disconnected from PC', 'info', 1300);
        }
    }

    // ---------------------------------------------------------------------
    // Receiver messages
    // ---------------------------------------------------------------------

    function normalizeTarget(target) {
        if (!target || typeof target !== 'object') return null;
        return {
            detected: target.detected === true,
            title: typeof target.title === 'string' ? target.title : '',
            process: typeof target.process === 'string' ? target.process : '',
            minimized: target.minimized === true
        };
    }

    function normalizePlayback(playback) {
        if (!playback || typeof playback !== 'object') return null;
        return {
            hasMedia: playback.hasMedia === true,
            isPlaying: playback.isPlaying === true,
            isPaused: playback.isPaused === true,
            isAudio: playback.isAudio === true,
            canSeek: playback.canSeek !== false,
            positionTicks: Number(playback.positionTicks) || 0,
            durationTicks: Number(playback.durationTicks) || 0,
            volume: Number(playback.volume) || 0,
            isMuted: playback.isMuted === true,
            title: typeof playback.title === 'string' ? playback.title : '',
            subtitle: typeof playback.subtitle === 'string' ? playback.subtitle : '',
            chapterTitle: typeof playback.chapterTitle === 'string' ? playback.chapterTitle : '',
            playbackState: typeof playback.playbackState === 'string' ? playback.playbackState : 'idle'
        };
    }

    function handleMessage(message, ws) {
        if (message.type === 'ready') {
            clearConnectTimeout();
            state.authenticated = true;
            state.wsState = 'connected';
            state.authFailed = false;
            state.authError = '';
            state.manualDisconnect = false;
            state.reconnectAttempt = 0;
            state.lastConnectError = '';
            state.receiverVersion = typeof message.version === 'string' ? message.version : '';
            state.target = normalizeTarget(message.target);
            state.playback = normalizePlayback(message.playback);
            if (typeof message.token === 'string' && message.token) {
                state.config.token = message.token;
                state.config.authMode = 'token';
                state.password = '';
            } else if (message.authMode === 'pin') {
                state.config.authMode = 'pin';
            }
            if (message.user && typeof message.user.name === 'string' && message.user.name) {
                state.config.username = message.user.name;
            }
            state.pendingAuthMode = '';
            persistConfig();
            if (message.commands && typeof message.commands === 'object') {
                applyReceiverCommands(message.commands);
            }

            if (state.formConnecting) {
                setFormBusy(false);
                hideTestResult();
                closeSheet();
            }
            updateUI();
            showToast('Connected to PC', 'ok', 1000);
            return;
        }

        if (message.type === 'status') {
            state.target = normalizeTarget(message.target);
            if (message.playback) state.playback = normalizePlayback(message.playback);
            state.statusRequested = false;
            stopStatusSpinner();
            updateUI();
            return;
        }

        if (message.type === 'result') {
            handleCommandResult(message);
            return;
        }

        if (message.type === 'bindings' || message.type === 'commands') {
            if (message.commands && typeof message.commands === 'object') {
                applyReceiverCommands(message.commands);
                showToast('Windows key bindings updated', 'info', 1300);
            }
            return;
        }

        if (message.type === 'error') {
            var code = typeof message.code === 'string' ? message.code : 'ERROR';
            var text = (typeof message.message === 'string' && message.message) ||
                ERROR_TEXT[code] || 'Remote error.';

            if (code === 'AUTH_EXPIRED' ||
                (code === 'AUTH_FAILED' && state.pendingAuthMode === 'token')) {
                clearConnectTimeout();
                state.config.token = '';
                state.config.authMode = 'emby';
                persistConfig();
                state.authenticated = false;
                state.wsState = 'offline';
                state.authFailed = false;
                state.manualDisconnect = true;
                state.authError = code === 'AUTH_EXPIRED' ? text : 'Session expired. Sign in with your Emby account again.';
                state.lastConnectError = state.authError;
                state.target = null;
                state.playback = null;
                state.pendingAuthMode = '';
                setFormBusy(false);
                stopStatusSpinner();
                openSheet(true);
                showTestResult('error', state.authError);
                updateUI();
                showToast(state.authError, 'error', 2400);
                return;
            }

            if (code === 'AUTH_FAILED' || code === 'FORBIDDEN_USER' ||
                code === 'EMBY_UNAVAILABLE' || code === 'EMBY_NOT_CONFIGURED' ||
                code === 'RATE_LIMITED') {
                clearConnectTimeout();
                state.authFailed = true;
                state.manualDisconnect = true;
                state.authenticated = false;
                state.wsState = 'error';
                state.authError = text;
                state.lastConnectError = text;
                state.pendingAuthMode = '';
                if (state.formConnecting) {
                    setFormBusy(false);
                    showTestResult('error', text);
                }
                updateUI();
                showToast(text, 'error', 2400);
                return;
            }

            if (code === 'AUTH_REQUIRED') {
                reconnectNow();
                return;
            }
            showToast(text, 'error', 2200);
            return;
        }
    }

    function applyReceiverCommands(commands) {
        state.receiverCommands = commands;

        var hints = document.querySelectorAll('[data-hint]');
        for (var i = 0; i < hints.length; i++) {
            var hintEl = hints[i];
            var id = hintEl.getAttribute('data-hint');
            var info = commands[id];
            if (info && typeof info.shortcut === 'string' && info.shortcut) {
                hintEl.textContent = info.shortcut;
            }
        }

        var playInfo = commands['play.toggle'];
        if (el.playNote && playInfo && typeof playInfo.shortcut === 'string') {
            el.playNote.textContent = playInfo.shortcut + ' to play / pause';
        }
    }

    function handleCommandResult(message) {
        if (message.target) state.target = normalizeTarget(message.target);
        if (message.playback) state.playback = normalizePlayback(message.playback);
        if (message.target || message.playback) updateUI();

        var pending = state.pending.get(message.id);
        if (!pending) return;
        window.clearTimeout(pending.timeout);
        state.pending.delete(message.id);

        if (message.ok === true) {
            if (!pending.quiet) {
                showToast(pending.label + ' sent', 'ok', 850);
            }
            return;
        }

        var code = typeof message.code === 'string' ? message.code : 'ERROR';
        var now = Date.now();
        if (pending.quiet && state.lastErrorCode === code && now - state.lastErrorAt < 1300) {
            return;
        }
        state.lastErrorCode = code;
        state.lastErrorAt = now;

        var text = ERROR_TEXT[code] || (typeof message.message === 'string' && message.message) || 'Command failed.';
        showToast(text, 'error', 2500);
    }

    // ---------------------------------------------------------------------
    // Sending commands
    // ---------------------------------------------------------------------

    function pulse(button, duration) {
        if (!button) return;
        if (button._pulseTimer) window.clearTimeout(button._pulseTimer);
        button.classList.add('is-pressed');
        button._pulseTimer = window.setTimeout(function () {
            button.classList.remove('is-pressed');
            button._pulseTimer = null;
        }, duration || 120);
    }

    function sendCommand(command, button, options) {
        options = options || {};
        var meta = COMMAND_META[command];
        if (!meta) return;

        if (!isConnected()) {
            if (!state.config.host) {
                openSheet();
            } else if (state.authFailed) {
                openSheet();
            } else {
                showToast('Not connected to PC — tap the status pill to reconnect.', 'error', 1900);
            }
            return;
        }

        if (state.pending.size >= MAX_PENDING) {
            showToast('Slow down — still sending to the PC.', 'error', 1400);
            return;
        }

        var id = 'c' + (++state.sequence) + '_' + Date.now().toString(36);
        var quiet = options.quiet === true;
        var timeout = window.setTimeout(function () {
            if (!state.pending.has(id)) return;
            state.pending.delete(id);
            if (!quiet) {
                showToast('No response from the receiver — check the PC.', 'error', 2200);
            }
        }, COMMAND_TIMEOUT_MS);

        state.pending.set(id, {
            command: command,
            label: meta.label,
            quiet: quiet,
            timeout: timeout
        });

        try {
            state.ws.send(JSON.stringify({ type: 'command', id: id, command: command }));
        } catch (e) {
            window.clearTimeout(timeout);
            state.pending.delete(id);
            showToast('Could not send the command — reconnecting.', 'error', 1900);
            try { state.ws.close(); } catch (closeError) { /* ignore */ }
            return;
        }

        if (navigator.vibrate) {
            try { navigator.vibrate(quiet ? 4 : 8); } catch (e) { /* ignore */ }
        }
        if (!quiet && !options.skipPulse) pulse(button, 120);
    }

    function requestStatus() {
        if (!isConnected()) {
            reconnectNow();
            return;
        }
        if (state.statusRequested) return;
        state.statusRequested = true;
        startStatusSpinner();
        try {
            state.ws.send(JSON.stringify({ type: 'status' }));
        } catch (e) {
            state.statusRequested = false;
            stopStatusSpinner();
            return;
        }
        state.statusSpinnerTimer = window.setTimeout(function () {
            state.statusRequested = false;
            stopStatusSpinner();
        }, 2500);
    }

    function startStatusSpinner() {
        if (el.targetRefresh) el.targetRefresh.classList.add('is-spinning');
    }

    function stopStatusSpinner() {
        state.statusSpinnerTimer = clearTimer(state.statusSpinnerTimer);
        state.statusRequested = false;
        if (el.targetRefresh) el.targetRefresh.classList.remove('is-spinning');
    }

    // ---------------------------------------------------------------------
    // Rendering
    // ---------------------------------------------------------------------

    function formatPlaybackTime(ticks) {
        var total = Math.max(0, Math.round((Number(ticks) || 0) / 10000000));
        var hours = Math.floor(total / 3600);
        var minutes = Math.floor((total % 3600) / 60);
        var seconds = total % 60;
        var mm = (minutes < 10 ? '0' : '') + minutes;
        var ss = (seconds < 10 ? '0' : '') + seconds;
        return (hours > 0 ? hours + ':' : '') + mm + ':' + ss;
    }

    function updateUI() {
        if (!el.statusPill) return;

        var pillState;
        var pillLabel;
        var pillAria;
        var targetState;
        var targetText = '';
        var targetTitle = '';
        var address = formatAddress(state.config);
        var playback = state.playback;

        if (state.wsState === 'connected') {
            pillState = 'connected';
            pillLabel = 'Connected';
            pillAria = 'Connection status: Connected to PC. Tap for connection settings.';

            if (playback && playback.hasMedia) {
                targetState = 'ready';
                var modeText = playback.isPaused ? 'Paused' : playback.isPlaying ? 'Playing' : 'Ready';
                var timeText = playback.durationTicks > 0 ?
                    ' · ' + formatPlaybackTime(playback.positionTicks) + ' / ' + formatPlaybackTime(playback.durationTicks) : '';
                targetText = modeText + ': ' + (playback.title || 'Current media') + timeText;
                targetTitle = [playback.title, playback.subtitle, playback.chapterTitle].filter(Boolean).join(' · ');
            } else if (state.target && state.target.detected) {
                targetState = 'ready';
                targetText = 'PC ready · ' + (state.target.title || state.target.process || 'Emby External Launcher');
                targetTitle = [state.target.title, state.target.process].filter(Boolean).join(' · ');
            } else if (state.target) {
                targetState = 'warning';
                targetText = 'PC not detected — open Emby External Launcher on your PC';
                targetTitle = 'The launcher did not report an active foreground window.';
            } else {
                targetState = 'warning';
                targetText = 'Checking playback status on the PC…';
            }
        } else if (state.authFailed || state.wsState === 'error') {
            var embyMode = state.config.authMode === 'emby';
            pillState = 'error';
            pillLabel = embyMode ? 'Sign in' : 'PIN error';
            pillAria = 'Connection status: ' + (embyMode ? 'Sign in failed.' : 'PIN rejected.') + ' Tap to open connection settings.';
            targetState = 'error';
            targetText = state.authError || (embyMode ? 'Sign in failed — open connection settings' : 'PIN rejected — open connection settings');
            targetTitle = targetText;
        } else if (state.wsState === 'connecting') {
            pillState = 'connecting';
            pillLabel = 'Linking';
            pillAria = 'Connection status: Connecting to PC.';
            targetState = 'connecting';
            targetText = address ? 'Connecting to ' + address + '…' : 'Connecting…';
            targetTitle = targetText;
        } else {
            pillState = 'offline';
            pillLabel = 'Offline';
            pillAria = 'Connection status: Offline. Tap to reconnect.';
            targetState = 'offline';
            if (!state.config.host) {
                targetText = 'Find your Windows PC to connect';
            } else if (state.manualDisconnect) {
                targetText = state.authError || 'Disconnected · tap the status pill to reconnect';
            } else if (state.reconnectTimer) {
                targetText = 'PC unreachable — retrying ' + address;
            } else {
                targetText = 'Not connected · ' + address;
            }
            targetTitle = targetText;
        }

        el.statusPill.setAttribute('data-state', pillState);
        el.statusLabel.textContent = pillLabel;
        el.statusPill.setAttribute('aria-label', pillAria);

        el.targetBar.setAttribute('data-state', targetState);
        el.targetText.textContent = targetText;
        if (targetTitle) {
            el.targetBar.setAttribute('title', targetTitle);
        } else {
            el.targetBar.removeAttribute('title');
        }

        if (el.disconnectBtn) {
            el.disconnectBtn.disabled = !state.config.host;
        }
        if (el.receiverMeta) {
            if (state.wsState === 'connected') {
                el.receiverMeta.textContent = state.receiverVersion ? 'Emby Remote v' + state.receiverVersion : 'Emby Remote connected';
            } else if (state.config.host) {
                el.receiverMeta.textContent = 'Saved ' + address;
            } else {
                el.receiverMeta.textContent = '';
            }
        }
        updateTouchpadStatus();
    }

    function showToast(text, kind, duration) {
        if (!el.toast) return;
        el.toast.textContent = text;
        el.toast.setAttribute('data-kind', kind || 'ok');
        el.toast.classList.add('is-visible');
        if (state.toastTimer) window.clearTimeout(state.toastTimer);
        state.toastTimer = window.setTimeout(function () {
            el.toast.classList.remove('is-visible');
            state.toastTimer = null;
        }, duration || 1400);
    }

    // ---------------------------------------------------------------------
    // Sheet + form
    // ---------------------------------------------------------------------

    function setOverlayBridge(open) {
        state.overlayOpen = open;
        try {
            if (window.AndroidRemote && typeof window.AndroidRemote.setOverlayOpen === 'function') {
                window.AndroidRemote.setOverlayOpen(open);
            }
        } catch (e) {
            // Running in a plain browser rather than the Android shell.
        }
    }

    function setDiscoveryStatus(text, kind) {
        if (!el.discoveryStatus) return;
        el.discoveryStatus.textContent = text;
        el.discoveryStatus.setAttribute('data-state', kind || 'searching');
    }

    function applyDiscoveredServer(server) {
        if (!server) return;
        state.config.host = server.host;
        state.config.port = Number(server.port) || DEFAULT_PORT;
        state.config.serverName = server.name || '';
        if (el.hostInput) el.hostInput.value = state.config.host;
        if (el.portInput) el.portInput.value = String(state.config.port);
        persistConfig();
    }

    function renderDiscoveredServers(list) {
        if (!el.serverSelect) return;
        el.serverSelect.innerHTML = '';
        if (!list.length) {
            el.serverSelect.hidden = true;
            if (state.config.host) {
                setDiscoveryStatus('No new PC found by scan. Using saved PC at ' + formatAddress(state.config) + '.', 'empty');
            } else {
                setDiscoveryStatus('No Windows PC found. Make sure Emby External Launcher is running with Emby Remote enabled and both devices are on the same Wi-Fi, then tap Scan again.', 'empty');
            }
            return;
        }

        var selectedIndex = 0;
        for (var i = 0; i < list.length; i++) {
            var option = document.createElement('option');
            option.value = String(i);
            option.textContent = (list[i].name || 'Windows PC') + ' — ' + list[i].host + ':' + list[i].port;
            el.serverSelect.appendChild(option);
            if (state.config.host && state.config.host === list[i].host &&
                Number(state.config.port) === Number(list[i].port)) {
                selectedIndex = i;
            }
        }
        el.serverSelect.value = String(selectedIndex);
        el.serverSelect.hidden = false;
        applyDiscoveredServer(list[selectedIndex]);
        setDiscoveryStatus('Found ' + (list[selectedIndex].name || 'Windows PC') + ' at ' +
            list[selectedIndex].host + ':' + list[selectedIndex].port + '. Sign in with your Emby account.', 'found');
    }

    function requestDiscovery() {
        if (state.discovering) return;
        if (!window.AndroidRemote || typeof window.AndroidRemote.discover !== 'function') {
            setDiscoveryStatus('Automatic discovery is unavailable here. Use the manual connection section below.', 'empty');
            return;
        }
        state.discovering = true;
        if (el.discoverBtn) el.discoverBtn.disabled = true;
        setDiscoveryStatus('Searching for your PC on this Wi-Fi…', 'searching');
        if (state.discoveryTimer) state.discoveryTimer = clearTimer(state.discoveryTimer);
        state.discoveryTimer = window.setTimeout(function () {
            state.discoveryTimer = null;
            if (!state.discovering) return;
            state.discovering = false;
            if (el.discoverBtn) el.discoverBtn.disabled = false;
            renderDiscoveredServers([]);
        }, DISCOVERY_TIMEOUT_MS);
        try {
            window.AndroidRemote.discover();
        } catch (e) {
            state.discovering = false;
            state.discoveryTimer = clearTimer(state.discoveryTimer);
            if (el.discoverBtn) el.discoverBtn.disabled = false;
            setDiscoveryStatus('Discovery could not start. Use the manual connection section below.', 'error');
        }
    }

    window.__onRemoteDiscovery = function (payloadJson) {
        state.discoveryTimer = clearTimer(state.discoveryTimer);
        state.discovering = false;
        if (el.discoverBtn) el.discoverBtn.disabled = false;
        var list = [];
        try {
            list = JSON.parse(payloadJson || '[]');
        } catch (e) {
            list = [];
        }
        if (!Array.isArray(list)) list = [];
        state.discoveredServers = list;
        renderDiscoveredServers(list);
    };

    function openSheet(force) {
        if (state.sheetOpen) return;
        if (state.sheetHideTimer) {
            state.sheetHideTimer = clearTimer(state.sheetHideTimer);
        }

        el.hostInput.value = state.config.host || '';
        el.portInput.value = String(state.config.port || DEFAULT_PORT);
        el.pinInput.value = state.config.pin || DEFAULT_PIN;
        el.usernameInput.value = state.config.username || '';
        el.passwordInput.value = '';
        state.password = '';
        hideTestResult();
        if (!state.formConnecting) setFormBusy(false);

        el.sheetBackdrop.hidden = false;
        state.sheetOpen = true;
        document.body.classList.add('sheet-open');
        setOverlayBridge(true);

        if (!isConnected() && !state.discovering) requestDiscovery();

        // Add the transition class on the next frame so the slide-in is visible.
        window.requestAnimationFrame(function () {
            if (state.sheetOpen) el.sheetBackdrop.classList.add('is-open');
        });
    }

    function closeSheet() {
        if (!state.sheetOpen) return;
        state.sheetOpen = false;
        el.sheetBackdrop.classList.remove('is-open');
        document.body.classList.remove('sheet-open');
        setOverlayBridge(false);

        state.sheetHideTimer = window.setTimeout(function () {
            state.sheetHideTimer = null;
            if (!state.sheetOpen) el.sheetBackdrop.hidden = true;
        }, 230);
    }

    function setFormBusy(busy, label) {
        state.formConnecting = busy === true;
        if (!el.connectBtn) return;
        el.connectBtn.disabled = state.formConnecting;
        if (el.legacyConnectBtn) el.legacyConnectBtn.disabled = state.formConnecting;
        if (el.testBtn) el.testBtn.disabled = state.formConnecting;
        if (el.discoverBtn) el.discoverBtn.disabled = state.formConnecting || state.discovering;
        el.connectBtn.textContent = state.formConnecting ? (label || 'Signing in…') : 'Sign in & connect';
    }

    function showTestResult(kind, text) {
        if (!el.testResult) return;
        el.testResult.hidden = false;
        el.testResult.setAttribute('data-state', kind);
        el.testResult.textContent = text;
    }

    function hideTestResult() {
        if (!el.testResult) return;
        el.testResult.hidden = true;
        el.testResult.textContent = '';
        el.testResult.removeAttribute('data-state');
    }

    function readForm() {
        var parsed = parseConnectionInput(el.hostInput.value, el.portInput.value, el.pinInput.value);
        if (parsed.ok) {
            // Normalize visible fields so a pasted URL clearly maps to host + port.
            el.hostInput.value = parsed.config.host;
            el.portInput.value = String(parsed.config.port);
        }
        return parsed;
    }

    function onSubmitConnect(event) {
        if (event) event.preventDefault();

        if (!state.config.host) {
            var manual = parseConnectionInput(el.hostInput.value, el.portInput.value, el.pinInput.value);
            if (manual.ok) {
                state.config.host = manual.config.host;
                state.config.port = manual.config.port;
            }
        }
        if (!state.config.host) {
            showTestResult('error', 'No Windows PC selected. Tap Scan again or use the manual connection section below.');
            setDiscoveryStatus('No Windows PC found yet. Make sure the server is enabled on your PC and both devices are on the same Wi-Fi.', 'empty');
            return;
        }

        var username = String(el.usernameInput.value || '').trim();
        var password = String(el.passwordInput.value || '');
        if (!username) {
            showTestResult('error', 'Enter your Emby username.');
            focusField('username');
            return;
        }
        if (!password) {
            showTestResult('error', 'Enter your Emby password.');
            focusField('password');
            return;
        }

        state.config.username = username;
        state.config.authMode = 'emby';
        state.config.token = '';
        state.password = password;
        persistConfig();
        state.manualDisconnect = false;
        state.authFailed = false;
        state.authError = '';
        state.lastConnectError = '';
        state.reconnectAttempt = 0;
        hideTestResult();
        setFormBusy(true, 'Signing in…');
        connect({ reset: true, forceEmby: true, password: password });
    }

    function onSubmitLegacyConnect(event) {
        if (event) event.preventDefault();
        var parsed = readForm();
        if (!parsed.ok) {
            showTestResult('error', parsed.message);
            focusField(parsed.field);
            return;
        }

        state.config.host = parsed.config.host;
        state.config.port = parsed.config.port;
        state.config.pin = parsed.config.pin;
        state.config.token = '';
        state.config.authMode = 'pin';
        state.password = '';
        persistConfig();
        state.manualDisconnect = false;
        state.authFailed = false;
        state.authError = '';
        state.lastConnectError = '';
        state.reconnectAttempt = 0;
        hideTestResult();
        setFormBusy(true, 'Connecting…');
        connect({ reset: true, useLegacyPin: true });
    }

    function focusField(field) {
        var target = field === 'host' ? el.hostInput :
            field === 'port' ? el.portInput :
            field === 'pin' ? el.pinInput :
            field === 'username' ? el.usernameInput :
            field === 'password' ? el.passwordInput : null;
        if (target) {
            try { target.focus(); } catch (e) { /* ignore */ }
        }
    }

    function fetchJsonWithTimeout(url, timeoutMs) {
        var controller = null;
        if (typeof AbortController !== 'undefined') {
            controller = new AbortController();
        }
        var timer = null;
        var timeoutPromise = new Promise(function (resolve, reject) {
            timer = window.setTimeout(function () {
                if (controller) {
                    try { controller.abort(); } catch (e) { /* ignore */ }
                }
                reject(new Error('timeout'));
            }, timeoutMs);
        });

        var fetchPromise = fetch(url, {
            method: 'GET',
            cache: 'no-store',
            signal: controller ? controller.signal : undefined
        });

        return Promise.race([fetchPromise, timeoutPromise]).then(function (response) {
            return { response: response };
        }, function (error) {
            throw error;
        }).then(function (result) {
            if (timer) window.clearTimeout(timer);
            return result.response;
        }, function (error) {
            if (timer) window.clearTimeout(timer);
            throw error;
        });
    }

    function testConnection() {
        var parsed = readForm();
        if (!parsed.ok) {
            showTestResult('error', parsed.message);
            focusField(parsed.field);
            return;
        }

        if (state.testTimer) state.testTimer = clearTimer(state.testTimer);
        hideTestResult();
        el.testBtn.disabled = true;
        el.testBtn.textContent = 'Testing…';
        showTestResult('pending', 'Contacting the receiver at ' + formatAddress(parsed.config) + '…');

        var cfg = parsed.config;

        fetchJsonWithTimeout(healthUrl(cfg), 4000).then(function (response) {
            if (!response.ok) {
                if (response.status === 403) {
                    throw new Error('forbidden');
                }
                throw new Error('http_' + response.status);
            }
            return response.json();
        }).then(function (data) {
            if (!data || data.ok !== true ||
                (data.service !== 'media-remote-receiver' && data.service !== 'emby-launcher-remote')) {
                throw new Error('not_receiver');
            }
            if (data.dryRun === true) {
                showTestResult('error', 'Receiver reachable (v' + (data.version || '?') + '), but it is running in DRY-RUN mode. Keys will not reach Windows. Start it without --dry-run on the PC.');
                return;
            }
            var targetLine = data.targetDetected === true ?
                'Media playback is active on the PC.' :
                'Launcher remote server is reachable.';
            showTestResult('ok', 'Server reachable' + (data.version ? ' (v' + data.version + ')' : '') + '. ' + targetLine + ' Tap Connect with PIN to pair.');
        }).catch(function (error) {
            var message;
            if (error && error.message === 'timeout') {
                message = 'No response from ' + formatAddress(cfg) + '. Check the launcher and Wi-Fi.';
            } else if (error && error.message === 'forbidden') {
                message = 'The receiver refused this connection. Make sure the phone is on the same local network.';
            } else if (error && error.message === 'not_receiver') {
                message = 'That address answered, but it is not an Emby Remote server.';
            } else {
                message = 'Could not reach ' + formatAddress(cfg) + '. Check the PC address, port, and that Emby Remote is enabled.';
            }
            showTestResult('error', message);
        }).then(function () {
            if (state.formConnecting) return;
            el.testBtn.disabled = false;
            el.testBtn.textContent = 'Test connection';
        });
    }

    // ---------------------------------------------------------------------
    // Full-screen touchpad / mouse protocol
    // ---------------------------------------------------------------------

    function nextMouseId() {
        state.touchpad.mouseSequence += 1;
        return 'm' + state.touchpad.mouseSequence + '_' + Date.now().toString(36);
    }

    function sendMouse(action, payload, options) {
        options = options || {};
        if (!isConnected()) {
            if (!options.silent) showToast('Not connected to PC', 'error', 1400);
            return false;
        }
        var message = { type: 'mouse', action: action };
        if (payload) {
            for (var key in payload) {
                if (Object.prototype.hasOwnProperty.call(payload, key)) message[key] = payload[key];
            }
        }
        if (options.id) message.id = options.id;
        try {
            state.ws.send(JSON.stringify(message));
            return true;
        } catch (e) {
            if (!options.silent) showToast('Touchpad connection lost — reconnecting.', 'error', 1600);
            reconnectNow();
            return false;
        }
    }

    function touchpadVibrate(ms) {
        if (navigator.vibrate) {
            try { navigator.vibrate(ms); } catch (e) { /* ignore */ }
        }
    }

    function updateTouchpadStatus() {
        if (!el.touchpadStatus) return;
        var connected = isConnected();
        el.touchpadStatus.textContent = connected ? 'Connected · Windows cursor active' : 'Not connected — tap Exit to reconnect';
        el.touchpadStatus.setAttribute('data-state', connected ? 'online' : 'offline');
    }

    function enterTouchpad() {
        if (state.touchpad.open) return;
        if (state.sheetOpen) closeSheet();
        resetTouchpadState();
        state.touchpad.open = true;
        el.touchpadOverlay.hidden = false;
        document.body.classList.add('touchpad-open');
        setOverlayBridge(true);
        updateTouchpadStatus();
        if (!isConnected()) showToast('Connect to your PC to use the touchpad', 'info', 1800);
    }

    function exitTouchpad() {
        if (!state.touchpad.open) return;
        releaseTouchpadDrag(true);
        resetTouchpadState();
        state.touchpad.open = false;
        el.touchpadOverlay.hidden = true;
        el.touchpadDragBadge.hidden = true;
        el.touchpadRipple.hidden = true;
        document.body.classList.remove('touchpad-open');
        setOverlayBridge(state.sheetOpen);
        updateTouchpadStatus();
    }

    function clearTouchpadTimers() {
        var t = state.touchpad;
        if (t.longPressTimer) { window.clearTimeout(t.longPressTimer); t.longPressTimer = null; }
        if (t.pendingTapTimer) { window.clearTimeout(t.pendingTapTimer); t.pendingTapTimer = null; }
        if (t.rafId) { window.cancelAnimationFrame(t.rafId); t.rafId = 0; }
    }

    function cancelPendingTap() {
        var t = state.touchpad;
        if (t.pendingTapTimer) {
            window.clearTimeout(t.pendingTapTimer);
            t.pendingTapTimer = null;
            t.lastTapAt = 0;
        }
    }

    function resetTouchpadState() {
        clearTouchpadTimers();
        var t = state.touchpad;
        t.pointers.clear();
        t.activeId = null;
        t.dragActive = false;
        t.moved = false;
        t.accumX = 0;
        t.accumY = 0;
        t.wheelAccum = 0;
        t.scrollLastY = null;
        if (el.touchpadDragBadge) el.touchpadDragBadge.hidden = true;
        if (el.touchpadRipple) el.touchpadRipple.hidden = true;
    }

    function handleTouchpadDisconnected() {
        if (!el.touchpadOverlay) return;
        // The Windows server releases held buttons when the socket closes;
        // clear local drag/tap state so a reconnect starts clean.
        releaseTouchpadDrag(false);
        resetTouchpadState();
        if (state.touchpad.open) updateTouchpadStatus();
    }

    function showTouchpadRipple(x, y) {
        if (!el.touchpadRipple) return;
        el.touchpadRipple.hidden = false;
        el.touchpadRipple.style.left = x + 'px';
        el.touchpadRipple.style.top = y + 'px';
        el.touchpadRipple.style.animation = 'none';
        void el.touchpadRipple.offsetWidth;
        el.touchpadRipple.style.animation = '';
        window.setTimeout(function () {
            if (el.touchpadRipple) el.touchpadRipple.hidden = true;
        }, 430);
    }

    function releaseTouchpadDrag(sendUp) {
        var t = state.touchpad;
        if (t.longPressTimer) { window.clearTimeout(t.longPressTimer); t.longPressTimer = null; }
        if (!t.dragActive) return;
        t.dragActive = false;
        if (el.touchpadDragBadge) el.touchpadDragBadge.hidden = true;
        if (sendUp) sendMouse('leftUp');
    }

    function flushTouchpadMove() {
        var t = state.touchpad;
        t.rafId = 0;
        if (!state.touchpad.open) { t.accumX = 0; t.accumY = 0; return; }
        var dx = Math.max(-2000, Math.min(2000, Math.round(t.accumX * 1.75)));
        var dy = Math.max(-2000, Math.min(2000, Math.round(t.accumY * 1.75)));
        t.accumX = 0;
        t.accumY = 0;
        if (dx === 0 && dy === 0) return;
        sendMouse('move', { dx: dx, dy: dy }, { silent: true });
    }

    function queueTouchpadMove(dx, dy) {
        var t = state.touchpad;
        t.accumX += dx;
        t.accumY += dy;
        if (!t.rafId) t.rafId = window.requestAnimationFrame(flushTouchpadMove);
    }

    function touchpadTap(x, y) {
        var t = state.touchpad;
        var now = performance.now();
        showTouchpadRipple(x, y);
        if (t.pendingTapTimer && now - t.lastTapAt <= 320 &&
            Math.hypot(x - t.lastTapX, y - t.lastTapY) <= 42) {
            window.clearTimeout(t.pendingTapTimer);
            t.pendingTapTimer = null;
            t.lastTapAt = 0;
            sendMouse('doubleClick');
            touchpadVibrate(14);
            return;
        }
        cancelPendingTap();
        t.lastTapAt = now;
        t.lastTapX = x;
        t.lastTapY = y;
        t.pendingTapTimer = window.setTimeout(function () {
            t.pendingTapTimer = null;
            t.lastTapAt = 0;
            sendMouse('leftClick');
        }, 230);
    }

    function touchpadPointerDown(event) {
        if (!state.touchpad.open) return;
        if (event.target && event.target.closest && event.target.closest('button')) return;
        event.preventDefault();
        var t = state.touchpad;
        try { el.touchpadSurface.setPointerCapture(event.pointerId); } catch (e) { /* ignore */ }
        var point = {
            x: event.clientX,
            y: event.clientY,
            startX: event.clientX,
            startY: event.clientY,
            startAt: performance.now(),
            pointerType: event.pointerType
        };
        t.pointers.set(event.pointerId, point);

        if (t.pointers.size === 1) {
            t.activeId = event.pointerId;
            t.startX = t.lastX = event.clientX;
            t.startY = t.lastY = event.clientY;
            t.moved = false;
            t.dragActive = false;
            t.downAt = performance.now();
            t.wheelAccum = 0;
            t.scrollLastY = null;
            if (t.longPressTimer) window.clearTimeout(t.longPressTimer);
            t.longPressTimer = window.setTimeout(function () {
                t.longPressTimer = null;
                if (!t.open || t.pointers.size !== 1 || t.moved || t.dragActive) return;
                if (!isConnected()) {
                    showToast('Not connected to PC', 'error', 1400);
                    return;
                }
                t.dragActive = true;
                if (el.touchpadDragBadge) el.touchpadDragBadge.hidden = false;
                sendMouse('leftDown');
                touchpadVibrate(18);
            }, 460);
            return;
        }

        if (t.pointers.size === 2) {
            if (t.longPressTimer) { window.clearTimeout(t.longPressTimer); t.longPressTimer = null; }
            if (t.dragActive) releaseTouchpadDrag(true);
            cancelPendingTap();
            t.moved = true;
            var pts = Array.from(t.pointers.values());
            t.scrollLastY = (pts[0].y + pts[1].y) / 2;
            t.wheelAccum = 0;
            return;
        }

        // 3+ fingers: cancel gesture to avoid stray input.
        if (t.longPressTimer) { window.clearTimeout(t.longPressTimer); t.longPressTimer = null; }
        releaseTouchpadDrag(true);
        cancelPendingTap();
        t.moved = true;
    }

    function touchpadPointerMove(event) {
        if (!state.touchpad.open) return;
        var t = state.touchpad;
        var point = t.pointers.get(event.pointerId);
        if (!point) return;
        event.preventDefault();
        point.x = event.clientX;
        point.y = event.clientY;

        if (t.pointers.size >= 2) {
            if (t.pointers.size !== 2) return;
            var pts = Array.from(t.pointers.values());
            var avgY = (pts[0].y + pts[1].y) / 2;
            if (t.scrollLastY === null) { t.scrollLastY = avgY; return; }
            var deltaY = avgY - t.scrollLastY;
            t.scrollLastY = avgY;
            t.wheelAccum += deltaY;
            if (Math.abs(t.wheelAccum) >= 22) {
                var notches = Math.trunc(t.wheelAccum / 22);
                t.wheelAccum -= notches * 22;
                // Swiping fingers up scrolls content down (negative Windows wheel delta).
                sendMouse('wheel', { delta: Math.max(-1200, Math.min(1200, -notches * 120)) });
            }
            return;
        }

        if (event.pointerId !== t.activeId) return;
        var dx = point.x - t.lastX;
        var dy = point.y - t.lastY;
        t.lastX = point.x;
        t.lastY = point.y;
        if (!t.moved) {
            var totalDx = point.x - t.startX;
            var totalDy = point.y - t.startY;
            if (Math.hypot(totalDx, totalDy) > 8) {
                t.moved = true;
                if (t.longPressTimer) { window.clearTimeout(t.longPressTimer); t.longPressTimer = null; }
            }
        }
        if (dx !== 0 || dy !== 0) queueTouchpadMove(dx, dy);
    }

    function touchpadPointerUp(event) {
        if (!state.touchpad.open) return;
        var t = state.touchpad;
        var point = t.pointers.get(event.pointerId);
        if (!point) return;
        event.preventDefault();
        t.pointers.delete(event.pointerId);
        try { el.touchpadSurface.releasePointerCapture(event.pointerId); } catch (e) { /* ignore */ }
        if (event.pointerId === t.activeId) {
            if (t.longPressTimer) { window.clearTimeout(t.longPressTimer); t.longPressTimer = null; }
            if (t.rafId) { window.cancelAnimationFrame(t.rafId); t.rafId = 0; }
            flushTouchpadMove();
            if (t.dragActive) {
                releaseTouchpadDrag(true);
            } else if (event.type !== 'pointercancel' && !t.moved &&
                       performance.now() - t.downAt < 420) {
                touchpadTap(event.clientX, event.clientY);
            }
            t.activeId = null;
        }
        if (t.pointers.size === 0) {
            t.scrollLastY = null;
            t.wheelAccum = 0;
            t.moved = false;
            t.dragActive = false;
        } else if (t.pointers.size === 1) {
            // Continue only after all fingers lift; prevents cursor jumps on grip changes.
            var remaining = Array.from(t.pointers.entries())[0];
            t.activeId = remaining[0];
            t.lastX = remaining[1].x;
            t.lastY = remaining[1].y;
            t.startX = remaining[1].x;
            t.startY = remaining[1].y;
            t.moved = true;
        }
    }

    function bindTouchpad() {
        if (!el.touchpadSurface) return;
        el.touchpadSurface.addEventListener('pointerdown', touchpadPointerDown, { passive: false });
        el.touchpadSurface.addEventListener('pointermove', touchpadPointerMove, { passive: false });
        el.touchpadSurface.addEventListener('pointerup', touchpadPointerUp, { passive: false });
        el.touchpadSurface.addEventListener('pointercancel', touchpadPointerUp, { passive: false });
        el.touchpadSurface.addEventListener('lostpointercapture', function (event) {
            if (state.touchpad.open && state.touchpad.pointers.has(event.pointerId)) touchpadPointerUp(event);
        });
        el.touchpadSurface.addEventListener('contextmenu', function (event) { event.preventDefault(); });
        el.touchpadExitBtn.addEventListener('click', exitTouchpad);
        el.touchpadRightClickBtn.addEventListener('pointerdown', function (event) {
            event.preventDefault();
            event.stopPropagation();
            sendMouse('rightClick');
            touchpadVibrate(10);
        });
        el.touchpadRightClickBtn.addEventListener('click', function (event) {
            event.preventDefault();
            event.stopPropagation();
        });
    }

    // ---------------------------------------------------------------------
    // Event binding + boot
    // ---------------------------------------------------------------------

    function bindRepeatButton(button, command) {
        var active = false;
        var delayTimer = null;
        var intervalTimer = null;

        function stop() {
            if (!active) return;
            active = false;
            if (delayTimer) window.clearTimeout(delayTimer);
            if (intervalTimer) window.clearInterval(intervalTimer);
            delayTimer = null;
            intervalTimer = null;
            button.classList.remove('is-pressed');
        }

        function begin(event) {
            if (active) return;
            if (event && typeof event.button === 'number' && event.button !== 0) return;
            active = true;
            if (event && typeof event.pointerId === 'number' && button.setPointerCapture) {
                try { button.setPointerCapture(event.pointerId); } catch (e) { /* ignore */ }
            }
            button.classList.add('is-pressed');
            sendCommand(command, button, { quiet: false, skipPulse: true });

            delayTimer = window.setTimeout(function () {
                if (!active) return;
                intervalTimer = window.setInterval(function () {
                    if (!active) return;
                    if (!isConnected()) {
                        stop();
                        return;
                    }
                    sendCommand(command, button, { quiet: true });
                }, REPEAT_INTERVAL_MS);
            }, REPEAT_DELAY_MS);
        }

        button.addEventListener('pointerdown', function (event) {
            if (event.pointerType === 'mouse' && event.button !== 0) return;
            event.preventDefault();
            begin(event);
        });
        button.addEventListener('pointerup', stop);
        button.addEventListener('pointercancel', stop);
        button.addEventListener('lostpointercapture', stop);
        button.addEventListener('click', function (event) {
            event.preventDefault();
        });
        button.addEventListener('keydown', function (event) {
            if (event.key !== 'Enter' && event.key !== ' ') return;
            event.preventDefault();
            if (event.repeat) return;
            sendCommand(command, button, { quiet: false, skipPulse: true });
            pulse(button, 140);
        });
        button.addEventListener('contextmenu', function (event) {
            event.preventDefault();
        });
    }

    function bindButtons() {
        var buttons = document.querySelectorAll('[data-command]');
        for (var i = 0; i < buttons.length; i++) {
            (function (button) {
                var command = button.getAttribute('data-command');
                if (!command || !COMMAND_META[command]) return;

                if (button.getAttribute('data-repeat') === 'true') {
                    bindRepeatButton(button, command);
                } else {
                    button.addEventListener('click', function () {
                        sendCommand(command, button, { quiet: false });
                    });
                }
            })(buttons[i]);
        }
    }

    function bindUi() {
        el.settingsBtn.addEventListener('click', function () { openSheet(); });
        el.statusPill.addEventListener('click', function () {
            if (state.wsState === 'connected' || state.authFailed || !state.config.host) {
                openSheet();
            } else {
                reconnectNow();
            }
        });
        el.closeSheetBtn.addEventListener('click', closeSheet);
        el.sheetBackdrop.addEventListener('click', function (event) {
            if (event.target === el.sheetBackdrop) closeSheet();
        });
        el.connectForm.addEventListener('submit', onSubmitConnect);
        el.legacyForm.addEventListener('submit', onSubmitLegacyConnect);
        el.testBtn.addEventListener('click', testConnection);
        if (el.discoverBtn) el.discoverBtn.addEventListener('click', requestDiscovery);
        if (el.serverSelect) {
            el.serverSelect.addEventListener('change', function () {
                var index = Number(el.serverSelect.value);
                if (state.discoveredServers[index]) {
                    applyDiscoveredServer(state.discoveredServers[index]);
                    hideTestResult();
                    updateUI();
                }
            });
        }
        el.disconnectBtn.addEventListener('click', function () {
            disconnect(true);
            closeSheet();
        });
        el.targetRefresh.addEventListener('click', requestStatus);
        if (el.mouseModeBtn) el.mouseModeBtn.addEventListener('click', enterTouchpad);
        bindTouchpad();

        // Hide stale test feedback while editing any connection field.
        [el.hostInput, el.portInput, el.pinInput, el.usernameInput, el.passwordInput].forEach(function (input) {
            if (!input) return;
            input.addEventListener('input', function () {
                if (!el.testResult.hidden) hideTestResult();
            });
        });

        document.addEventListener('keydown', function (event) {
            if (event.key === 'Escape' && state.sheetOpen) {
                closeSheet();
            }
        });

        window.addEventListener('online', function () {
            if (!state.manualDisconnect && !state.authFailed && state.config.host && !isConnected()) {
                state.reconnectAttempt = 0;
                if (state.reconnectTimer) state.reconnectTimer = clearTimer(state.reconnectTimer);
                connect();
            }
        });

        document.addEventListener('visibilitychange', function () {
            if (document.visibilityState === 'hidden' && state.touchpad.open) {
                releaseTouchpadDrag(true);
                resetTouchpadState();
            }
            if (document.visibilityState === 'visible' && !state.manualDisconnect && !state.authFailed &&
                state.config.host && !isConnected() && state.wsState !== 'connecting') {
                state.reconnectAttempt = 0;
                if (state.reconnectTimer) state.reconnectTimer = clearTimer(state.reconnectTimer);
                connect();
            }
        });

        window.addEventListener('beforeunload', function () {
            if (state.touchpad.open) {
                releaseTouchpadDrag(true);
            }
            if (state.ws) {
                try { state.ws.close(); } catch (e) { /* ignore */ }
            }
        });

        // Called by MainActivity when Android's back button is pressed while the
        // connection sheet or the full-screen touchpad is open.
        window.__remoteCloseOverlay = function () {
            if (state.touchpad.open) exitTouchpad();
            else closeSheet();
        };
    }

    function cacheElements() {
        el.statusPill = document.getElementById('statusPill');
        el.statusLabel = document.getElementById('statusLabel');
        el.mouseModeBtn = document.getElementById('mouseModeBtn');
        el.settingsBtn = document.getElementById('settingsBtn');
        el.targetBar = document.getElementById('targetBar');
        el.targetText = document.getElementById('targetText');
        el.targetRefresh = document.getElementById('targetRefresh');
        el.playNote = document.getElementById('playNote');
        el.toast = document.getElementById('toast');
        el.touchpadOverlay = document.getElementById('touchpadOverlay');
        el.touchpadSurface = document.getElementById('touchpadSurface');
        el.touchpadStatus = document.getElementById('touchpadStatus');
        el.touchpadExitBtn = document.getElementById('touchpadExitBtn');
        el.touchpadRightClickBtn = document.getElementById('touchpadRightClickBtn');
        el.touchpadRipple = document.getElementById('touchpadRipple');
        el.touchpadDragBadge = document.getElementById('touchpadDragBadge');
        el.sheetBackdrop = document.getElementById('sheetBackdrop');
        el.settingsSheet = document.getElementById('settingsSheet');
        el.closeSheetBtn = document.getElementById('closeSheetBtn');
        el.connectForm = document.getElementById('connectForm');
        el.legacyForm = document.getElementById('legacyForm');
        el.legacyConnectBtn = document.getElementById('legacyConnectBtn');
        el.discoverBtn = document.getElementById('discoverBtn');
        el.discoveryStatus = document.getElementById('discoveryStatus');
        el.serverSelect = document.getElementById('serverSelect');
        el.usernameInput = document.getElementById('usernameInput');
        el.passwordInput = document.getElementById('passwordInput');
        el.hostInput = document.getElementById('hostInput');
        el.portInput = document.getElementById('portInput');
        el.pinInput = document.getElementById('pinInput');
        el.testResult = document.getElementById('testResult');
        el.testBtn = document.getElementById('testBtn');
        el.connectBtn = document.getElementById('connectBtn');
        el.disconnectBtn = document.getElementById('disconnectBtn');
        el.receiverMeta = document.getElementById('receiverMeta');
    }

    function init() {
        cacheElements();
        bindButtons();
        bindUi();
        updateUI();
        updateTouchpadStatus();

        if (state.config.host && state.config.authMode === 'token' && state.config.token) {
            connect();
        } else if (state.config.host && state.config.authMode === 'pin') {
            connect();
        } else {
            openSheet();
        }
    }

    if (document.readyState === 'loading') {
        document.addEventListener('DOMContentLoaded', init);
    } else {
        init();
    }
})();
