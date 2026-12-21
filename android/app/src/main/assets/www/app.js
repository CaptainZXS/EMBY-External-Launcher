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
        EMBY_TIMEOUT: 'The Emby server did not respond in time. Check the server address and network.',
        EMBY_TLS_ERROR: 'The secure HTTPS connection to the Emby server failed.',
        EMBY_SERVER_ERROR: 'The Emby server reported an error while signing in.',
        NOT_EMBY: 'That address did not identify as an Emby server.',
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
        BAD_REQUEST: 'The receiver could not read that command.',
        ITEM_NOT_FOUND: 'The selected Emby item was not found on this server.',
        PLAYER_NOT_INSTALLED: 'The external player is not installed on the PC. Install PotPlayer or configure its executable path.',
        PLAYER_PATH_INVALID: 'The configured player executable was not found on the PC.',
        PLAYER_ERROR: 'The media could not be started on the PC.',
        PLAYBACK_FAILED: 'The external player could not switch to that item.'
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
        discoveredReceivers: [],
        receiverDiscovering: false,
        receiverDiscoveryTimer: null,
        embyServers: [],
        embyDiscovering: false,
        embyDiscoveryTimer: null,
        selectedServer: null,
        wizardStep: 1,
        wizardLoginBackStep: 1,
        serverProbes: new Map(),
        serverProbeSeq: 0,
        wsRequests: new Map(),
        libraryOpen: false,
        libraryStateAction: '',
        libraryGridKey: '',
        libraryLayoutTimer: null,
        emby: null,
        library: null,
        browserEmby: null,
        appVisible: true,
        appForeground: true,
        settingsSheetOpen: false,
        settingsHideTimer: null,
        liveBg: null,
        liveBgLayer: 'A',
        liveBgStatus: null,
        directEmbySignedIn: false,
        embyAuthSeq: 0,
        embyAuthWaiters: new Map(),
        initRestorePromise: null,
        libraryRefresh: null,
        libraryRefreshSnapshot: null,
        libraryArtworkRevision: 0,
        playerSheetOpen: false,
        playerConfig: null,
        playerDraft: null,
        playerConfigBusy: false,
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
        var fallback = {
            host: '', port: DEFAULT_PORT, pin: DEFAULT_PIN, token: '', username: '', authMode: 'emby',
            embyServerUrl: '', embyServerName: '', embyServerId: ''
        };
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
            return {
                host: host, port: Math.floor(port), pin: pin, token: token, username: username, authMode: authMode,
                embyServerUrl: typeof parsed.embyServerUrl === 'string' ? parsed.embyServerUrl.trim() : '',
                embyServerName: typeof parsed.embyServerName === 'string' ? parsed.embyServerName.trim() : '',
                embyServerId: typeof parsed.embyServerId === 'string' ? parsed.embyServerId.trim() : ''
            };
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
                authMode: state.config.authMode || 'emby',
                embyServerUrl: state.config.embyServerUrl || '',
                embyServerName: state.config.embyServerName || '',
                embyServerId: state.config.embyServerId || ''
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
        state.wsRequests.forEach(function (request) {
            window.clearTimeout(request.timer);
            try { request.reject({ code: 'OFFLINE', message: 'Connection to the PC was closed.' }); } catch (e) { /* ignore */ }
        });
        state.wsRequests.clear();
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
        syncLiveBackground();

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
                        serverUrl: cfg.embyServerUrl || (state.selectedServer && state.selectedServer.url) || '',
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
        syncLiveBackground();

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
                showTestResult('error', 'Could not reach Emby Remote on your PC. Check that Emby External Launcher is running and both devices are on the same Wi-Fi.');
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
            openConnectionWizard({ step: 1 });
            return;
        }
        if (state.authFailed) {
            openConnectionWizard({
                step: state.config.embyServerUrl ? 3 : 1,
                message: state.authError
            });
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
        state.directEmbySignedIn = false;
        state.password = '';
        state.config.token = '';
        state.config.authMode = 'emby';
        state.config.host = '';
        state.config.port = DEFAULT_PORT;
        state.config.username = '';
        state.config.embyServerUrl = '';
        state.config.embyServerName = '';
        state.config.embyServerId = '';
        state.selectedServer = null;
        persistConfig();
        if (state.emby) {
            try { state.emby.signOut(); } catch (e) { /* ignore */ }
        }
        handleTouchpadDisconnected();
        setFormBusy(false);
        stopStatusSpinner();
        updateUI();
        syncLiveBackground();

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

    function normalizeLivePreview(preview) {
        if (!preview || typeof preview !== 'object') return null;
        return {
            supported: preview.supported !== false,
            available: preview.available !== false,
            code: typeof preview.code === 'string' ? preview.code : '',
            message: typeof preview.message === 'string' ? preview.message : '',
            mode: typeof preview.mode === 'string' ? preview.mode : '',
            fps: Number(preview.fps) || 0,
            maxWidth: Number(preview.maxWidth) || 0,
            frameUrl: typeof preview.frameUrl === 'string' ? preview.frameUrl : '',
            itemId: typeof preview.itemId === 'string' ? preview.itemId : '',
            positionTicks: Number(preview.positionTicks) || 0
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
            itemId: typeof playback.itemId === 'string' ? playback.itemId : '',
            mediaType: typeof playback.mediaType === 'string' ? playback.mediaType : '',
            title: typeof playback.title === 'string' ? playback.title : '',
            subtitle: typeof playback.subtitle === 'string' ? playback.subtitle : '',
            chapterTitle: typeof playback.chapterTitle === 'string' ? playback.chapterTitle : '',
            playbackState: typeof playback.playbackState === 'string' ? playback.playbackState : 'idle',
            livePreview: normalizeLivePreview(playback.livePreview)
        };
    }

    // ---------------------------------------------------------------------
    // Live video background + glass appearance
    // ---------------------------------------------------------------------

    function liveBackgroundApi() {
        return window.MediaRemoteLiveBackground || null;
    }

    function appIsVisible() {
        var visible = state.appForeground !== false && state.appVisible !== false;
        try {
            if (typeof document.visibilityState === 'string' && document.visibilityState === 'hidden') visible = false;
        } catch (e) { /* ignore */ }
        return visible;
    }

    function liveBackgroundContext() {
        var connected = isConnected();
        return {
            connected: connected,
            authenticated: state.authenticated === true,
            connectionLost: !!(state.config.host && !connected && state.wsState !== 'connecting'),
            libraryOpen: state.libraryOpen === true,
            appVisible: appIsVisible(),
            playback: state.playback,
            host: state.config.host,
            port: state.config.port,
            token: state.config.token || '',
            pin: state.config.pin || ''
        };
    }

    function showLiveBackgroundFrame(url) {
        if (!url || !el.liveBackground) return;
        el.liveBackground.hidden = false;
        if (document.body && document.body.classList) document.body.classList.add('live-bg-active');
        var nextIsA = state.liveBgLayer !== 'A';
        var next = nextIsA ? el.liveBgFrameA : el.liveBgFrameB;
        var current = nextIsA ? el.liveBgFrameB : el.liveBgFrameA;
        if (!next) return;
        try { next.src = url; } catch (e) { /* ignore */ }
        if (next.classList) next.classList.add('is-active');
        if (current && current.classList) current.classList.remove('is-active');
        state.liveBgLayer = nextIsA ? 'A' : 'B';
    }

    function clearLiveBackgroundFrame() {
        state.liveBgLayer = 'A';
        if (el.liveBackground) el.liveBackground.hidden = true;
        if (document.body && document.body.classList) document.body.classList.remove('live-bg-active');
        [el.liveBgFrameA, el.liveBgFrameB].forEach(function (img) {
            if (!img) return;
            if (img.classList) img.classList.remove('is-active');
            try { img.removeAttribute('src'); } catch (e) { /* ignore */ }
        });
    }

    function renderLiveBackgroundStatus(status) {
        state.liveBgStatus = status || null;
        if (!el.liveBgStatus) return;
        var text = status && status.message ? status.message :
            (status && status.reason === 'disabled' ? 'Live video background is off.' : 'Live video background is idle.');
        el.liveBgStatus.textContent = text;
        var kind = status ? (status.statusKind || status.reason || 'idle') : 'idle';
        if (status && status.reason === 'disabled') kind = 'off';
        else if (status && (status.reason === 'unsupported' || status.reason === 'unavailable' || status.statusKind === 'unsupported')) kind = 'unsupported';
        else if (status && (status.statusKind === 'error' || status.statusKind === 'error-cleared' || status.reason === 'disconnected' || status.statusKind === 'unauthorized')) kind = 'error';
        else if (status && status.mode === 'stream' && status.show) kind = 'active';
        else if (status && status.mode === 'hold' && status.show) kind = 'paused';
        el.liveBgStatus.setAttribute('data-state', kind);
        if (document.body && document.body.classList && status) {
            document.body.classList.toggle('live-bg-streaming', status.mode === 'stream' && status.show === true);
        }
    }

    function renderAppearanceSettings() {
        if (!state.liveBg) return;
        var settings = state.liveBg.getSettings();
        if (el.liveVideoEnabledToggle) el.liveVideoEnabledToggle.checked = settings.enabled;
        var percent = Math.round(settings.opacity * 100);
        if (el.glassOpacitySlider) el.glassOpacitySlider.value = String(percent);
        if (el.glassOpacityValue) el.glassOpacityValue.textContent = percent + '%';
        renderLiveBackgroundStatus(state.liveBg.getStatus());
    }

    function renderEmbyRefreshUi(snapshot) {
        state.libraryRefreshSnapshot = snapshot || null;
        var snap = snapshot || { phase: 'idle', running: false, stageStates: [] };
        if (el.refreshEmbyLibraryBtn) {
            el.refreshEmbyLibraryBtn.disabled = snap.running === true;
            el.refreshEmbyLibraryBtn.classList.toggle('is-loading', snap.running === true);
            el.refreshEmbyLibraryBtn.setAttribute('aria-busy', snap.running === true ? 'true' : 'false');
        }
        if (!el.embyRefreshPanel) return;
        var showPanel = snap.phase && snap.phase !== 'idle';
        el.embyRefreshPanel.hidden = !showPanel;
        if (!showPanel) return;
        el.embyRefreshPanel.setAttribute('data-phase', snap.phase || 'idle');
        if (el.embyRefreshStatusText) el.embyRefreshStatusText.textContent = snap.statusText || '';
        var pct = typeof snap.percentage === 'number' && isFinite(snap.percentage) ? snap.percentage : null;
        if (el.embyRefreshPercent) {
            if (pct !== null) {
                el.embyRefreshPercent.hidden = false;
                el.embyRefreshPercent.textContent = Math.round(pct) + '%';
            } else {
                el.embyRefreshPercent.hidden = true;
                el.embyRefreshPercent.textContent = '';
            }
        }
        if (el.embyRefreshProgressTrack) {
            el.embyRefreshProgressTrack.classList.toggle('is-indeterminate', snap.indeterminate === true);
            el.embyRefreshProgressTrack.classList.toggle('is-complete', snap.phase === 'syncing' || snap.phase === 'success');
            el.embyRefreshProgressTrack.classList.toggle('is-error', snap.phase === 'failed');
            if (pct !== null) {
                el.embyRefreshProgressTrack.setAttribute('aria-valuenow', String(pct));
                el.embyRefreshProgressTrack.setAttribute('aria-valuetext', Math.round(pct) + '%');
            } else {
                el.embyRefreshProgressTrack.removeAttribute('aria-valuenow');
                el.embyRefreshProgressTrack.setAttribute('aria-valuetext',
                    snap.indeterminate ? 'Indeterminate — waiting for server-reported progress' : (snap.statusText || ''));
            }
        }
        if (el.embyRefreshProgressBar) {
            if (snap.indeterminate === true) el.embyRefreshProgressBar.style.width = '';
            else if (snap.phase === 'syncing' || snap.phase === 'success') el.embyRefreshProgressBar.style.width = '100%';
            else el.embyRefreshProgressBar.style.width = (pct !== null ? Math.max(0, Math.min(100, pct)) : 0) + '%';
        }
        if (el.embyRefreshElapsed) el.embyRefreshElapsed.textContent = snap.elapsedText || '';
        if (el.embyRefreshEta) el.embyRefreshEta.textContent = snap.etaText || '';
        if (el.embyRefreshStages) {
            var stages = snap.stageStates || [];
            var stageElements = {
                scanning: el.embyRefreshStageScanning,
                metadata: el.embyRefreshStageMetadata,
                artwork: el.embyRefreshStageArtwork,
                synchronizing: el.embyRefreshStageSynchronizing
            };
            for (var i = 0; i < stages.length; i++) {
                var li = stageElements[stages[i].id] ||
                    el.embyRefreshStages.querySelector('[data-stage="' + stages[i].id + '"]');
                if (!li) continue;
                li.setAttribute('data-state', stages[i].state || 'pending');
                li.classList.toggle('is-active', stages[i].state === 'active');
                li.classList.toggle('is-done', stages[i].state === 'done');
                li.classList.toggle('is-error', stages[i].state === 'error');
                li.classList.toggle('is-pending', stages[i].state === 'pending');
            }
        }
        if (el.embyRefreshMessage) {
            var message = snap.message || '';
            if (snap.phase === 'success') {
                el.embyRefreshMessage.hidden = !message;
                el.embyRefreshMessage.setAttribute('data-state', 'success');
                el.embyRefreshMessage.textContent = message;
            } else if (snap.phase === 'failed') {
                el.embyRefreshMessage.hidden = !(message || snap.statusText);
                el.embyRefreshMessage.setAttribute('data-state', 'error');
                el.embyRefreshMessage.textContent = message || snap.statusText || 'Emby library refresh failed.';
            } else if (snap.phase === 'running' || snap.phase === 'requesting' || snap.phase === 'waiting' ||
                snap.phase === 'syncing') {
                el.embyRefreshMessage.hidden = true;
                el.embyRefreshMessage.removeAttribute('data-state');
                el.embyRefreshMessage.textContent = '';
            } else {
                el.embyRefreshMessage.hidden = true;
            }
        }
    }

    function invalidateArtworkCaches() {
        state.libraryArtworkRevision++;
        if (window.AndroidRemote && typeof window.AndroidRemote.clearEmbyImageCache === 'function') {
            try { window.AndroidRemote.clearEmbyImageCache(); } catch (e) { /* ignore */ }
        }
    }

    async function syncAppAfterEmbyScan() {
        invalidateArtworkCaches();
        if (state.emby) {
            var session = state.emby.getSnapshot();
            if (!session || session.status !== 'active') {
                await state.emby.retry();
                session = state.emby.getSnapshot();
            }
            if (!session || session.status !== 'active') {
                throw new Error('Your Emby session is not active. Sign in again to reload the library.');
            }
        }
        if (!state.library) throw new Error('The library browser is not ready.');
        await state.library.forceRefresh();
        var librarySnap = state.library.getState();
        if (librarySnap && librarySnap.error) {
            throw new Error(librarySnap.error.message || 'The library reload failed.');
        }
        renderLibrary();
        showToast('Emby library refreshed and synchronized', 'ok', 1900);
    }

    function initializeEmbyLibraryRefresh() {
        var api = window.MediaRemoteLibraryRefresh;
        if (!api || typeof api.createLibraryRefreshController !== 'function') return;
        state.libraryRefresh = api.createLibraryRefreshController({
            request: function (method, path, body) {
                if (!state.emby) {
                    return Promise.reject({ code: 'AUTH_REQUIRED', message: 'Sign in to Emby first.' });
                }
                return state.emby.requestJson(method, path, body);
            },
            canStart: function () {
                if (!state.emby) return false;
                var snap = state.emby.getSnapshot();
                return !!snap && snap.status === 'active';
            },
            clearCaches: function () {
                if (window.AndroidRemote && typeof window.AndroidRemote.clearEmbyImageCache === 'function') {
                    try { window.AndroidRemote.clearEmbyImageCache(); } catch (e) { /* ignore */ }
                }
            },
            onSyncApp: syncAppAfterEmbyScan,
            onStateChange: function (snapshot) {
                renderEmbyRefreshUi(snapshot);
            }
        });
    }

    function initializeLiveBackground() {
        var api = liveBackgroundApi();
        if (!api || typeof api.createLiveBackgroundController !== 'function') return;
        state.liveBg = api.createLiveBackgroundController({
            document: document,
            window: window,
            storage: (function () { try { return window.localStorage; } catch (e) { return null; } })(),
            getContext: liveBackgroundContext,
            onFrame: function (url) { showLiveBackgroundFrame(url); },
            onClear: function () { clearLiveBackgroundFrame(); },
            onStatus: function (status) { renderLiveBackgroundStatus(status); }
        });
        renderAppearanceSettings();
        state.liveBg.syncNow();
    }

    function syncLiveBackground() {
        if (state.liveBg) state.liveBg.syncNow();
    }

    function openSettingsSheet() {
        if (state.touchpad.open) exitTouchpad();
        if (state.sheetOpen) closeSheet();
        if (state.playerSheetOpen) closePlayerSheet();
        if (!el.settingsBackdrop) return;
        if (state.settingsHideTimer) {
            state.settingsHideTimer = clearTimer(state.settingsHideTimer);
            el.settingsBackdrop.classList.remove('is-open');
        }
        renderAppearanceSettings();
        renderEmbyRefreshUi(state.libraryRefresh ? state.libraryRefresh.getState() : state.libraryRefreshSnapshot);
        el.settingsBackdrop.hidden = false;
        state.settingsSheetOpen = true;
        document.body.classList.add('sheet-open');
        refreshOverlayBridge();
        window.requestAnimationFrame(function () {
            if (state.settingsSheetOpen) el.settingsBackdrop.classList.add('is-open');
        });
    }

    function closeSettingsSheet() {
        if (!state.settingsSheetOpen) return;
        state.settingsSheetOpen = false;
        if (el.settingsBackdrop) el.settingsBackdrop.classList.remove('is-open');
        if (!state.sheetOpen && !state.playerSheetOpen) document.body.classList.remove('sheet-open');
        refreshOverlayBridge();
        state.settingsHideTimer = window.setTimeout(function () {
            state.settingsHideTimer = null;
            if (!state.settingsSheetOpen && el.settingsBackdrop) el.settingsBackdrop.hidden = true;
        }, 230);
    }

    function handleMessage(message, ws) {
        if (message.id && state.wsRequests.has(message.id)) {
            var pendingRequest = state.wsRequests.get(message.id);
            if (pendingRequest.types.indexOf(message.type) !== -1) {
                window.clearTimeout(pendingRequest.timer);
                state.wsRequests.delete(message.id);
                if (message.playback) state.playback = normalizePlayback(message.playback);
                if (message.target) state.target = normalizeTarget(message.target);
                if (message.playback || message.target) updateUI();
                if (message.playback) syncLiveBackground();
                pendingRequest.resolve(message);
                return;
            }
        }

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
            if (message.emby && typeof message.emby === 'object') {
                if (typeof message.emby.serverUrl === 'string' && message.emby.serverUrl) {
                    state.config.embyServerUrl = message.emby.serverUrl;
                }
                if (typeof message.emby.serverId === 'string' && message.emby.serverId) {
                    state.config.embyServerId = message.emby.serverId;
                }
                if (typeof message.emby.userName === 'string' && message.emby.userName) {
                    state.config.username = message.emby.userName;
                }
            }
            if (state.selectedServer && state.selectedServer.url &&
                (!state.config.embyServerUrl ||
                    state.config.embyServerUrl.replace(/\/+$/, '') === state.selectedServer.url.replace(/\/+$/, ''))) {
                state.config.embyServerUrl = state.selectedServer.url;
                state.config.embyServerName = state.selectedServer.name || '';
                state.config.embyServerId = state.selectedServer.id || state.config.embyServerId || '';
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
            handleEmbyReadyPayload(message);
            syncLiveBackground();
            if (state.emby && state.config.embyServerUrl &&
                state.emby.getSnapshot().status === 'offline') {
                state.emby.retry().then(function () { renderLibrary(); });
            }
            return;
        }

        if (message.type === 'status') {
            state.target = normalizeTarget(message.target);
            if (message.playback) state.playback = normalizePlayback(message.playback);
            state.statusRequested = false;
            stopStatusSpinner();
            updateUI();
            syncLiveBackground();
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
                if (state.emby) { try { state.emby.signOut(); } catch (e) { /* ignore */ } }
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
                syncLiveBackground();
                openConnectionWizard({
                    step: state.config.embyServerUrl ? 3 : 1,
                    message: state.authError
                });
                showTestResult('error', state.authError);
                updateUI();
                showToast(state.authError, 'error', 2400);
                return;
            }

            if (code === 'AUTH_FAILED' || code === 'FORBIDDEN_USER' ||
                code === 'EMBY_UNAVAILABLE' || code === 'EMBY_TIMEOUT' ||
                code === 'EMBY_TLS_ERROR' || code === 'EMBY_SERVER_ERROR' ||
                code === 'NOT_EMBY' || code === 'EMBY_NOT_CONFIGURED' ||
                code === 'INVALID_SERVER' || code === 'RATE_LIMITED') {
                clearConnectTimeout();
                if (state.directEmbySignedIn && state.pendingAuthMode === 'emby' &&
                    code !== 'EMBY_NOT_CONFIGURED' && code !== 'INVALID_SERVER') {
                    // Direct native Emby login already succeeded and the secure
                    // session is stored; the PC receiver link failed separately.
                    // Never drop the Emby session or reopen the login wizard.
                    setFormBusy(false);
                    state.pendingAuthMode = '';
                    state.authenticated = false;
                    state.wsState = 'offline';
                    state.manualDisconnect = true;
                    state.authFailed = false;
                    state.authError = 'Emby signed in · PC remote unavailable — tap to reconnect';
                    state.lastConnectError = text || 'PC remote unavailable';
                    updateUI();
                    showToast('Emby signed in, but PC remote is unavailable: ' + text, 'info', 2800);
                    return;
                }
                if (code === 'AUTH_FAILED' || code === 'FORBIDDEN_USER') {
                    if (state.emby) { try { state.emby.signOut(); } catch (e) { /* ignore */ } }
                }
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
                } else if (code === 'FORBIDDEN_USER' || code === 'INVALID_SERVER') {
                    openConnectionWizard({
                        step: state.config.embyServerUrl ? 3 : 1,
                        message: text
                    });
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
        if (message.playback) syncLiveBackground();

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
                targetText = 'Connect to your Emby server';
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

    // ---------------------------------------------------------------------
    // Emby server discovery, manual validation, login wizard and persistence
    // ---------------------------------------------------------------------

    function serverFromConfig() {
        if (!state.config.embyServerUrl) return null;
        return {
            id: state.config.embyServerId || '',
            name: state.config.embyServerName || state.config.host || 'Emby server',
            url: state.config.embyServerUrl
        };
    }

    function setConnStatus(stateName, text) {
        if (!el.embyDiscoveryStatus) return;
        el.embyDiscoveryStatus.textContent = text;
        el.embyDiscoveryStatus.setAttribute('data-state', stateName || 'searching');
    }

    function showConnError(target, text) {
        if (!target) return;
        target.textContent = text || '';
        target.hidden = !text;
    }

    function embyProbeErrorText(code) {
        switch (String(code || '')) {
            case 'INVALID_SERVER':
                return 'Enter a valid server address, for example http://192.168.0.104:8096.';
            case 'TIMEOUT':
            case 'EMBY_TIMEOUT':
                return 'The Emby server did not respond in time. Check the address and your network connection.';
            case 'NETWORK_ERROR':
            case 'NETWORK':
            case 'EMBY_UNAVAILABLE':
            case 'CONNECT_ERROR':
            case 'DNS_ERROR':
                return 'Could not reach the Emby server. Check the address and your network connection.';
            case 'TLS_ERROR':
            case 'EMBY_TLS_ERROR':
                return 'The secure HTTPS connection failed. Check the server certificate or address.';
            case 'CLEARTEXT_BLOCKED':
            case 'EMBY_CLEARTEXT_BLOCKED':
                return 'Android blocked the unencrypted connection to this server.';
            case 'EMBY_SERVER_ERROR':
                return 'The Emby server reported a server error. Try again in a moment.';
            case 'NOT_EMBY':
                return 'That address is not an Emby server.';
            default:
                if (/^HTTP_\d+$/.test(String(code || ''))) {
                    return 'The server could not be reached (HTTP ' + String(code).slice(5) + ').';
                }
                return 'Could not connect to the Emby server.';
        }
    }

    function normalizeEmbyBaseUrl(url) {
        var text = String(url == null ? '' : url).trim();
        if (!/^https?:\/\//i.test(text)) return '';
        try {
            var parsed = new URL(text);
            if (!parsed.hostname) return '';
            return (parsed.protocol + '//' + parsed.host + parsed.pathname).replace(/\/+$/, '');
        } catch (e) {
            return '';
        }
    }

    function embyNativeAuthAvailable() {
        return !!(window.AndroidRemote &&
            typeof window.AndroidRemote.authenticateEmby === 'function');
    }

    window.__onEmbyAuthResult = function (payload) {
        var data = payload;
        if (typeof payload === 'string') {
            try { data = JSON.parse(payload); } catch (e) { return; }
        }
        if (!data || !data.id) return;
        var waiter = state.embyAuthWaiters.get(data.id);
        if (!waiter) return;
        state.embyAuthWaiters.delete(data.id);
        window.clearTimeout(waiter.timer);
        if (waiter.controller) {
            try { waiter.controller.abort(); } catch (e) { /* ignore */ }
        }
        waiter.resolve(data);
    };

    function nativeAuthenticateEmby(serverUrl, username, password, timeoutMs) {
        return new Promise(function (resolve) {
            if (!embyNativeAuthAvailable()) {
                resolve({ ok: false, code: 'UNSUPPORTED', message: 'Native Emby sign-in is unavailable.' });
                return;
            }
            var id = 'auth' + (++state.embyAuthSeq) + '_' + Date.now().toString(36);
            var controller = null;
            try { if (typeof AbortController === 'function') controller = new AbortController(); } catch (e) { controller = null; }
            var timer = window.setTimeout(function () {
                if (!state.embyAuthWaiters.has(id)) return;
                state.embyAuthWaiters.delete(id);
                try {
                    if (typeof window.AndroidRemote.cancelEmbyAuth === 'function') {
                        window.AndroidRemote.cancelEmbyAuth(id);
                    }
                } catch (e) { /* ignore */ }
                resolve({
                    ok: false, code: 'EMBY_TIMEOUT',
                    message: 'The Emby server did not respond in time. Check the server address and network.'
                });
            }, timeoutMs || 30000);
            state.embyAuthWaiters.set(id, { resolve: resolve, timer: timer, controller: controller });
            try {
                window.AndroidRemote.authenticateEmby(serverUrl, username, password, id);
            } catch (e) {
                window.clearTimeout(timer);
                state.embyAuthWaiters.delete(id);
                resolve({
                    ok: false, code: 'EMBY_UNAVAILABLE',
                    message: 'Could not start native Emby sign-in on this device.'
                });
            }
        });
    }

    // ------------------------------------------------------- receiver auto-discovery

    function requestReceiverDiscovery() {
        if (state.receiverDiscovering) return;
        if (!window.AndroidRemote || typeof window.AndroidRemote.discover !== 'function') return;
        state.receiverDiscovering = true;
        if (state.receiverDiscoveryTimer) window.clearTimeout(state.receiverDiscoveryTimer);
        state.receiverDiscoveryTimer = window.setTimeout(function () {
            state.receiverDiscoveryTimer = null;
            state.receiverDiscovering = false;
        }, 3000);
        try {
            window.AndroidRemote.discover();
        } catch (e) {
            state.receiverDiscovering = false;
        }
    }

    window.__onRemoteDiscovery = function (payloadJson) {
        if (state.receiverDiscoveryTimer) {
            window.clearTimeout(state.receiverDiscoveryTimer);
            state.receiverDiscoveryTimer = null;
        }
        state.receiverDiscovering = false;
        var list = [];
        try { list = JSON.parse(payloadJson || '[]'); } catch (e) { list = []; }
        if (!Array.isArray(list)) list = [];
        state.discoveredReceivers = list.filter(function (item) {
            return item && typeof item.host === 'string' && item.host;
        }).map(function (item) {
            return {
                id: String(item.id || ''),
                name: String(item.name || item.host || 'Windows PC'),
                host: String(item.host),
                port: Number(item.port) || DEFAULT_PORT
            };
        });
        state.discoveredServers = state.discoveredReceivers;
    };

    // ------------------------------------------------------- Emby UDP 7359 discovery

    function startEmbyDiscovery() {
        if (!el.embyServerList) return;
        if (state.embyDiscoveryTimer) {
            window.clearTimeout(state.embyDiscoveryTimer);
            state.embyDiscoveryTimer = null;
        }
        state.embyServers = [];
        renderEmbyServers();
        showConnError(el.connStep1Error, '');
        setConnStatus('searching', 'Searching for Emby servers on your network…');
        if (!window.AndroidRemote || typeof window.AndroidRemote.discoverEmbyServers !== 'function') {
            state.embyDiscovering = false;
            setConnStatus('empty', 'Automatic discovery is unavailable here. Tap Skip to enter the server address.');
            return;
        }
        state.embyDiscovering = true;
        state.embyDiscoveryTimer = window.setTimeout(function () {
            if (!state.embyDiscovering) return;
            state.embyDiscovering = false;
            finalizeEmbyDiscovery();
        }, 4200);
        try {
            window.AndroidRemote.discoverEmbyServers();
        } catch (e) {
            state.embyDiscovering = false;
            finalizeEmbyDiscovery();
        }
    }

    function finalizeEmbyDiscovery() {
        if (!el.embyDiscoveryStatus) return;
        if (state.embyServers.length > 0) {
            setConnStatus('found', state.embyServers.length + (state.embyServers.length === 1 ? ' Emby server found' : ' Emby servers found'));
        } else {
            setConnStatus('empty', 'No Emby servers found on this network. Tap Skip to enter the server address.');
        }
    }

    window.__onEmbyServerDiscovery = function (payloadJson) {
        if (state.embyDiscoveryTimer) {
            window.clearTimeout(state.embyDiscoveryTimer);
            state.embyDiscoveryTimer = null;
        }
        state.embyDiscovering = false;
        var list = [];
        try { list = JSON.parse(payloadJson || '[]'); } catch (e) { list = []; }
        if (!Array.isArray(list)) list = [];
        var seen = {};
        var servers = [];
        for (var i = 0; i < list.length; i++) {
            var raw = list[i];
            if (!raw || typeof raw !== 'object') continue;
            var normalized = window.MediaRemoteLibrary
                ? window.MediaRemoteLibrary.normalizeManualServerUrl(raw.url || '')
                : '';
            if (!normalized) continue;
            var key = String(raw.id || normalized).toLowerCase();
            if (seen[key] || seen[normalized.toLowerCase()]) continue;
            seen[key] = true;
            seen[normalized.toLowerCase()] = true;
            servers.push({
                id: String(raw.id || normalized),
                name: String(raw.name || raw.host || 'Emby server'),
                url: normalized,
                host: String(raw.host || ''),
                port: Number(raw.port) || 0
            });
        }
        state.embyServers = servers;
        renderEmbyServers();
        finalizeEmbyDiscovery();
    };

    function renderEmbyServers() {
        if (!el.embyServerList) return;
        el.embyServerList.innerHTML = '';
        for (var i = 0; i < state.embyServers.length; i++) {
            (function (server) {
                var card = createEl('button', 'conn-server-card');
                card.type = 'button';
                card.setAttribute('role', 'listitem');
                card.setAttribute('data-server-id', server.id);
                var icon = createEl('span', 'conn-server-icon');
                icon.appendChild(svgUse('i-library', 'icon'));
                card.appendChild(icon);
                var copy = createEl('span', 'conn-server-copy');
                copy.appendChild(createEl('strong', 'conn-server-name', server.name));
                copy.appendChild(createEl('span', 'conn-server-url', server.url));
                card.appendChild(copy);
                card.appendChild(svgUse('i-forward', 'icon conn-server-arrow'));
                card.addEventListener('click', function () {
                    selectServerCandidate(server);
                });
                el.embyServerList.appendChild(card);
            })(state.embyServers[i]);
        }
    }

    // ------------------------------------------------------- server validation

    window.__onEmbyProbe = function (payload) {
        var data = payload;
        if (typeof payload === 'string') {
            try { data = JSON.parse(payload); } catch (e) { return; }
        }
        if (!data || !data.id) return;
        var pending = state.serverProbes.get(data.id);
        if (!pending) return;
        state.serverProbes.delete(data.id);
        window.clearTimeout(pending.timer);
        if (data.ok === true && data.server && data.server.url) {
            pending.resolve({
                ok: true,
                server: {
                    id: String(data.server.id || ''),
                    name: String(data.server.name || 'Emby server'),
                    url: String(data.server.url),
                    version: String(data.server.version || '')
                }
            });
        } else {
            var code = String(data.error || 'NETWORK_ERROR');
            pending.resolve({ ok: false, code: code, message: embyProbeErrorText(code) });
        }
    };

    function probeServerUrl(rawUrl) {
        var normalized = window.MediaRemoteLibrary
            ? window.MediaRemoteLibrary.normalizeManualServerUrl(rawUrl)
            : '';
        if (!normalized) {
            return Promise.resolve({
                ok: false, code: 'INVALID_SERVER', message: embyProbeErrorText('INVALID_SERVER')
            });
        }
        if (!window.AndroidRemote || typeof window.AndroidRemote.probeEmbyServer !== 'function') {
            return Promise.resolve({
                ok: false, code: 'UNSUPPORTED', message: 'Server validation is unavailable on this device.'
            });
        }
        return new Promise(function (resolve) {
            var id = 'probe' + (++state.serverProbeSeq) + '_' + Date.now().toString(36);
            var timer = window.setTimeout(function () {
                if (!state.serverProbes.has(id)) return;
                state.serverProbes.delete(id);
                resolve({ ok: false, code: 'TIMEOUT', message: embyProbeErrorText('TIMEOUT') });
            }, 12000);
            state.serverProbes.set(id, { resolve: resolve, timer: timer });
            try {
                window.AndroidRemote.probeEmbyServer(normalized, id);
            } catch (e) {
                window.clearTimeout(timer);
                state.serverProbes.delete(id);
                resolve({ ok: false, code: 'NETWORK_ERROR', message: embyProbeErrorText('NETWORK_ERROR') });
            }
        });
    }

    function selectServerCandidate(server) {
        if (!server || state.formConnecting) return;
        showConnError(el.connStep1Error, '');
        setConnStatus('searching', 'Checking ' + (server.name || server.url) + '…');
        probeServerUrl(server.url).then(function (result) {
            if (!result.ok) {
                setConnStatus('error', result.message);
                showConnError(el.connStep1Error, result.message);
                return;
            }
            state.selectedServer = result.server;
            state.wizardLoginBackStep = 1;
            showWizardStep(3);
        });
    }

    // ------------------------------------------------------- wizard UI

    function openConnectionWizard(options) {
        options = options || {};
        if (state.settingsSheetOpen) closeSettingsSheet();
        if (state.touchpad.open) exitTouchpad();
        if (state.playerSheetOpen) closePlayerSheet();
        if (state.libraryOpen) {
            state.libraryOpen = false;
            renderLibrary();
        }
        if (state.sheetHideTimer) {
            state.sheetHideTimer = clearTimer(state.sheetHideTimer);
            el.sheetBackdrop.classList.remove('is-open');
        }
        state.password = '';
        if (el.usernameInput) el.usernameInput.value = state.config.username || '';
        if (el.passwordInput) el.passwordInput.value = '';
        hideTestResult();
        showConnError(el.connStep1Error, '');
        showConnError(el.manualServerError, '');
        state.selectedServer = options.server || serverFromConfig() || null;
        var startStep = options.step || (state.selectedServer ? 3 : 1);
        if (startStep === 3 && !state.selectedServer) startStep = 1;
        if (!state.formConnecting) setFormBusy(false);
        el.sheetBackdrop.hidden = false;
        state.sheetOpen = true;
        document.body.classList.add('sheet-open');
        refreshOverlayBridge();
        requestReceiverDiscovery();
        showWizardStep(startStep);
        if (options.message) {
            if (startStep === 3) showTestResult('error', options.message);
            else if (startStep === 2) showConnError(el.manualServerError, options.message);
            else showConnError(el.connStep1Error, options.message);
        }
        window.requestAnimationFrame(function () {
            if (state.sheetOpen) el.sheetBackdrop.classList.add('is-open');
        });
    }

    function openSheet(force, options) {
        openConnectionWizard(options || {});
    }

    function showWizardStep(step) {
        state.wizardStep = step;
        if (el.connStep1) el.connStep1.hidden = step !== 1;
        if (el.connStep2) el.connStep2.hidden = step !== 2;
        if (el.connStep3) el.connStep3.hidden = step !== 3;
        if (el.connEyebrow) el.connEyebrow.textContent = 'Step ' + step + ' of 3';
        if (el.sheetTitle) {
            el.sheetTitle.textContent = step === 1 ? 'Find your Emby server'
                : step === 2 ? 'Server address' : 'Sign in to Emby';
        }
        if (step === 1) {
            showConnError(el.manualServerError, '');
            hideTestResult();
            if (state.embyServers.length > 0) {
                renderEmbyServers();
                finalizeEmbyDiscovery();
            } else if (!state.embyDiscovering) {
                startEmbyDiscovery();
            }
        } else if (step === 2) {
            hideTestResult();
            showConnError(el.manualServerError, '');
            if (el.manualServerInput) {
                var seed = state.selectedServer && state.selectedServer.url;
                if (seed) el.manualServerInput.value = seed;
            }
            setManualServerBusy(false);
            window.setTimeout(function () {
                try { if (el.manualServerInput) el.manualServerInput.focus(); } catch (e) { /* ignore */ }
            }, 180);
        } else if (step === 3) {
            showConnError(el.manualServerError, '');
            renderLoginServer();
            window.setTimeout(function () {
                try { if (el.usernameInput) el.usernameInput.focus(); } catch (e) { /* ignore */ }
            }, 180);
        }
    }

    function renderLoginServer() {
        var server = state.selectedServer;
        if (!server) {
            showWizardStep(1);
            return;
        }
        if (el.connServerName) el.connServerName.textContent = server.name || 'Emby server';
        if (el.connServerUrl) el.connServerUrl.textContent = server.url || '';
        if (el.usernameInput && !el.usernameInput.value) el.usernameInput.value = state.config.username || '';
    }

    function closeSheet() {
        if (!state.sheetOpen) return;
        state.sheetOpen = false;
        el.sheetBackdrop.classList.remove('is-open');
        if (!state.playerSheetOpen) document.body.classList.remove('sheet-open');
        refreshOverlayBridge();
        if (state.embyDiscoveryTimer) {
            state.embyDiscoveryTimer = clearTimer(state.embyDiscoveryTimer);
            state.embyDiscovering = false;
        }
        state.sheetHideTimer = window.setTimeout(function () {
            state.sheetHideTimer = null;
            if (!state.sheetOpen) el.sheetBackdrop.hidden = true;
        }, 230);
    }

    function setFormBusy(busy, label) {
        state.formConnecting = busy === true;
        if (el.connectBtn) {
            el.connectBtn.disabled = state.formConnecting;
            el.connectBtn.textContent = state.formConnecting ? (label || 'Signing in…') : 'Sign in';
        }
        if (el.connStep3PrevBtn) el.connStep3PrevBtn.disabled = state.formConnecting;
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

    function setManualServerBusy(busy) {
        state.manualConnecting = busy === true;
        if (el.manualConnectBtn) {
            el.manualConnectBtn.disabled = state.manualConnecting;
            el.manualConnectBtn.textContent = state.manualConnecting ? 'Connecting…' : 'Connect';
        }
        if (el.connStep2PrevBtn) el.connStep2PrevBtn.disabled = state.manualConnecting;
    }

    function onManualConnect() {
        if (state.manualConnecting) return;
        showConnError(el.manualServerError, '');
        var raw = el.manualServerInput ? el.manualServerInput.value : '';
        var normalized = window.MediaRemoteLibrary
            ? window.MediaRemoteLibrary.normalizeManualServerUrl(raw)
            : '';
        if (!normalized) {
            showConnError(el.manualServerError, embyProbeErrorText('INVALID_SERVER'));
            return;
        }
        if (el.manualServerInput) el.manualServerInput.value = normalized;
        setManualServerBusy(true);
        probeServerUrl(normalized).then(function (result) {
            setManualServerBusy(false);
            if (!result.ok) {
                showConnError(el.manualServerError, result.message);
                return;
            }
            state.selectedServer = result.server;
            state.wizardLoginBackStep = 2;
            showWizardStep(3);
        });
    }

    function directAuthErrorText(code) {
        switch (String(code || '')) {
            case 'AUTH_FAILED': return 'Invalid Emby username or password.';
            case 'FORBIDDEN_USER': return 'This Emby account is not allowed to sign in on this server.';
            case 'EMBY_TIMEOUT': return 'The Emby server did not respond in time. Check the server address and network.';
            case 'EMBY_TLS_ERROR': return 'The secure HTTPS connection to the Emby server failed.';
            case 'EMBY_SERVER_ERROR': return 'The Emby server reported an error while signing in.';
            case 'EMBY_UNAVAILABLE': return 'Could not reach the Emby server. Check the server address and network.';
            case 'RATE_LIMITED': return 'Too many sign-in attempts. Wait a moment and try again.';
            case 'NOT_EMBY': return 'That address is not an Emby server.';
            case 'INVALID_SERVER': return 'Enter a valid Emby server address.';
            default: return ERROR_TEXT[code] || 'Emby sign-in failed. Please try again.';
        }
    }

    function probeReceiverHealth(receiver, timeoutMs) {
        if (!window.fetch || !receiver || !receiver.host) return Promise.resolve(false);
        return new Promise(function (resolve) {
            var settled = false;
            var controller = null;
            try { if (typeof AbortController === 'function') controller = new AbortController(); } catch (e) { controller = null; }
            var timer = window.setTimeout(function () {
                if (settled) return;
                settled = true;
                try { if (controller) controller.abort(); } catch (e) { /* ignore */ }
                resolve(false);
            }, timeoutMs || 1400);
            var options = { method: 'GET', cache: 'no-store', credentials: 'omit' };
            if (controller) options.signal = controller.signal;
            try {
                fetch('http://' + formatHostForUrl(receiver.host) + ':' +
                    (Number(receiver.port) || DEFAULT_PORT) + '/api/health', options)
                    .then(function (response) {
                        if (settled) return;
                        settled = true;
                        window.clearTimeout(timer);
                        resolve(!!(response && response.ok));
                    }, function () {
                        if (settled) return;
                        settled = true;
                        window.clearTimeout(timer);
                        resolve(false);
                    });
            } catch (e) {
                if (settled) return;
                settled = true;
                window.clearTimeout(timer);
                resolve(false);
            }
        });
    }

    async function resolveReceiverForDirectAuth(server) {
        var pick = window.MediaRemoteLibrary ? window.MediaRemoteLibrary.pickReceiverForServer : null;
        if (!pick) return null;
        var candidate = pick(state.discoveredReceivers, server, state.config);
        if (candidate && candidate.host && await probeReceiverHealth(candidate, 1200)) return candidate;
        requestReceiverDiscovery();
        var deadline = Date.now() + 2400;
        while (Date.now() < deadline) {
            await new Promise(function (resolve) { window.setTimeout(resolve, 150); });
            var next = pick(state.discoveredReceivers, server, state.config);
            if (!next || !next.host) continue;
            var discovered = state.discoveredReceivers.some(function (r) {
                return r && r.host === next.host && Number(r.port) === Number(next.port);
            });
            var saved = state.config.host && state.config.host === next.host;
            if ((discovered || saved) && await probeReceiverHealth(next, 900)) return next;
        }
        if (state.config.host) {
            var savedReceiver = { host: state.config.host, port: Number(state.config.port) || DEFAULT_PORT };
            if (await probeReceiverHealth(savedReceiver, 900)) return savedReceiver;
        }
        return null;
    }

    async function onSubmitDirectConnect(server, username, password) {
        setFormBusy(true, 'Signing in…');
        showTestResult('pending', 'Checking Emby server…');
        var result = await state.emby.signInDirect(server.url, username, password);
        if (!result.ok) {
            setFormBusy(false);
            var message = result.message || directAuthErrorText(result.code);
            state.authError = result.code === 'AUTH_FAILED' ? message : '';
            state.lastConnectError = message;
            showTestResult('error', message);
            updateUI();
            return;
        }
        var savedHost = state.config.host || '';
        var savedPort = Number(state.config.port) || DEFAULT_PORT;
        state.config.username = username;
        state.config.embyServerUrl = result.session.serverUrl || server.url;
        state.config.embyServerName = (result.server && result.server.name) || server.name || state.config.embyServerName || '';
        state.config.embyServerId = (result.server && result.server.id) || state.config.embyServerId || server.id || '';
        state.config.host = savedHost;
        state.config.port = savedPort;
        state.config.authMode = 'emby';
        state.config.token = '';
        state.config.serverName = state.config.embyServerName;
        state.password = password;
        state.directEmbySignedIn = true;
        state.manualDisconnect = false;
        state.authFailed = false;
        state.authError = '';
        state.lastConnectError = '';
        state.reconnectAttempt = 0;
        state.pendingAuthMode = '';
        persistConfig();
        setFormBusy(false);
        hideTestResult();
        if (state.sheetOpen) closeSheet();
        updateUI();
        renderLibrary();
        showToast('Signed in as ' + (result.session.userName || username), 'ok', 1700);
        // The PC remote receiver link is separate from the Emby login. Link it
        // in the background without delaying or failing the authenticated
        // Emby session/library.
        if (savedHost) {
            connect({ reset: true, forceEmby: true, password: password });
        }
        resolveReceiverForDirectAuth(server).then(function (receiver) {
            if (!state.directEmbySignedIn) return;
            if (receiver && receiver.host) {
                var changed = state.config.host !== receiver.host ||
                    Number(state.config.port) !== Number(receiver.port);
                state.config.host = receiver.host;
                state.config.port = Number(receiver.port) || DEFAULT_PORT;
                state.authError = '';
                persistConfig();
                if (changed || !isConnected()) {
                    connect({ reset: true, forceEmby: true, password: state.password || password });
                }
            } else if (!isConnected()) {
                state.wsState = 'offline';
                state.authenticated = false;
                state.authError = 'Emby signed in · PC remote receiver not found — tap to reconnect';
                state.lastConnectError = 'PC remote receiver not found on this network';
                updateUI();
                showToast('Emby library connected. Open Emby External Launcher on your PC for remote control.', 'info', 3000);
            }
        });
    }

    function onSubmitConnect(event) {
        if (event) event.preventDefault();
        hideTestResult();
        var server = state.selectedServer || serverFromConfig();
        if (!server || !server.url) {
            showWizardStep(1);
            return;
        }
        state.selectedServer = server;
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
        if (embyNativeAuthAvailable() && state.emby) {
            onSubmitDirectConnect(server, username, password);
            return;
        }
        var receiver = window.MediaRemoteLibrary
            ? window.MediaRemoteLibrary.pickReceiverForServer(state.discoveredReceivers, server, state.config)
            : null;
        if (!receiver || !receiver.host) {
            showTestResult('error', 'Emby Remote was not found on your network. Make sure Emby External Launcher is running on your PC.');
            return;
        }
        state.config.host = receiver.host;
        state.config.port = Number(receiver.port) || DEFAULT_PORT;
        state.config.username = username;
        state.config.authMode = 'emby';
        state.config.token = '';
        state.config.embyServerUrl = server.url;
        state.config.embyServerName = server.name || '';
        state.config.embyServerId = server.id || '';
        state.config.serverName = server.name || '';
        state.password = password;
        persistConfig();
        state.manualDisconnect = false;
        state.authFailed = false;
        state.authError = '';
        state.lastConnectError = '';
        state.reconnectAttempt = 0;
        setFormBusy(true, 'Signing in…');
        showTestResult('pending', 'Signing in…');
        connect({ reset: true, forceEmby: true, password: password });
    }

    function focusField(field) {
        var target = field === 'username' ? el.usernameInput :
            field === 'password' ? el.passwordInput : null;
        if (target) {
            try { target.focus(); } catch (e) { /* ignore */ }
        }
    }

    // ---------------------------------------------------------------------
    // Select from Library: secure Emby session, artwork grid, playback handoff
    // ---------------------------------------------------------------------

    var embyRequestSeq = 0;
    var embyRequestWaiters = new Map();
    var embyImageSeq = 0;
    var embyImageWaiters = new Map();

    window.__onEmbyResponse = function (payload) {
        var data = payload;
        if (typeof payload === 'string') {
            try { data = JSON.parse(payload); } catch (e) { return; }
        }
        if (!data || !data.id) return;
        var waiter = embyRequestWaiters.get(data.id);
        if (!waiter) return;
        embyRequestWaiters.delete(data.id);
        window.clearTimeout(waiter.timer);
        waiter.resolve({
            status: Number(data.status) || 0,
            body: typeof data.body === 'string' ? data.body : '',
            error: typeof data.error === 'string' ? data.error : ''
        });
    };

    window.__onEmbyImageResult = function (payload) {
        var data = payload;
        if (typeof payload === 'string') {
            try { data = JSON.parse(payload); } catch (e) { return; }
        }
        if (!data || !data.id) return;
        var waiter = embyImageWaiters.get(data.id);
        if (!waiter) return;
        embyImageWaiters.delete(data.id);
        window.clearTimeout(waiter.timer);
        waiter.resolve({
            ok: data.ok === true,
            status: Number(data.status) || 0,
            mime: typeof data.mime === 'string' ? data.mime : '',
            dataUrl: typeof data.dataUrl === 'string' ? data.dataUrl : ''
        });
    };

    function nativeEmbyImage(itemId, type, tag, index, maxWidth) {
        return new Promise(function (resolve) {
            if (!window.AndroidRemote || typeof window.AndroidRemote.getEmbyImage !== 'function') {
                resolve({ ok: false, status: 0, mime: '', dataUrl: '' });
                return;
            }
            var id = 'img' + (++embyImageSeq) + '_' + Date.now().toString(36);
            var timer = window.setTimeout(function () {
                if (!embyImageWaiters.has(id)) return;
                embyImageWaiters.delete(id);
                resolve({ ok: false, status: 0, mime: '', dataUrl: '' });
            }, 20000);
            embyImageWaiters.set(id, { resolve: resolve, timer: timer });
            try {
                window.AndroidRemote.getEmbyImage(
                    String(itemId || ''), String(type || 'Primary'), String(tag || ''),
                    Math.floor(Number(index) || 0), Math.round(Number(maxWidth) || 320), id);
            } catch (e) {
                window.clearTimeout(timer);
                embyImageWaiters.delete(id);
                resolve({ ok: false, status: 0, mime: '', dataUrl: '' });
            }
        });
    }

    function embyNativeBridgeAvailable() {
        return !!(window.AndroidRemote &&
            typeof window.AndroidRemote.embyRequest === 'function' &&
            typeof window.AndroidRemote.getEmbySessionInfo === 'function' &&
            typeof window.AndroidRemote.saveEmbySession === 'function');
    }

    function nativeEmbyRequest(method, path, body) {
        return new Promise(function (resolve) {
            if (embyNativeBridgeAvailable()) {
                var id = 'emby' + (++embyRequestSeq) + '_' + Date.now().toString(36);
                var timer = window.setTimeout(function () {
                    if (!embyRequestWaiters.has(id)) return;
                    embyRequestWaiters.delete(id);
                    resolve({ status: 0, body: '', error: 'TIMEOUT' });
                }, 22000);
                embyRequestWaiters.set(id, { resolve: resolve, timer: timer });
                try {
                    window.AndroidRemote.embyRequest(method, path,
                        body == null ? '' : String(body), id);
                } catch (e) {
                    window.clearTimeout(timer);
                    embyRequestWaiters.delete(id);
                    resolve({ status: 0, body: '', error: 'BRIDGE_ERROR' });
                }
                return;
            }
            // Plain-browser fallback (no native secure store): token stays in memory only.
            var fb = state.browserEmby;
            if (!fb || !fb.session || !fb.session.serverUrl || !fb.session.accessToken) {
                resolve({ status: 0, body: '', error: 'BRIDGE_UNAVAILABLE' });
                return;
            }
            var headers = { 'X-Emby-Token': fb.session.accessToken, 'Accept': 'application/json' };
            var options = { method: method, headers: headers, cache: 'no-store' };
            if (method === 'POST') {
                headers['Content-Type'] = 'application/json';
                options.body = body == null ? '{}' : String(body);
            }
            fetch(fb.session.serverUrl.replace(/\/+$/, '') + path, options).then(function (response) {
                return response.text().then(function (text) {
                    resolve({ status: response.status, body: text, error: '' });
                });
            }).catch(function () {
                resolve({ status: 0, body: '', error: 'NETWORK_ERROR' });
            });
        });
    }

    function createAndroidEmbyAdapter() {
        var bridge = window.AndroidRemote;
        return {
            loadInfo: function () {
                try { return JSON.parse(bridge.getEmbySessionInfo() || '{}'); }
                catch (e) { return { hasSession: false }; }
            },
            save: function (session) {
                try {
                    return JSON.parse(bridge.saveEmbySession(
                        session.serverUrl, session.accessToken, session.userId,
                        session.userName, session.serverId) || '{}');
                } catch (e) { return { hasSession: false, saved: false }; }
            },
            clear: function () {
                try { bridge.clearEmbySession(); } catch (e) { /* ignore */ }
            },
            authenticate: function (serverUrl, username, password) {
                return nativeAuthenticateEmby(serverUrl, username, password, 30000);
            },
            request: nativeEmbyRequest
        };
    }

    function createBrowserEmbyAdapter() {
        return {
            loadInfo: function () {
                return state.browserEmby && state.browserEmby.info
                    ? state.browserEmby.info : { hasSession: false };
            },
            save: function (session) {
                state.browserEmby = {
                    info: {
                        hasSession: true, saved: false, serverUrl: session.serverUrl,
                        userId: session.userId, userName: session.userName, serverId: session.serverId
                    },
                    session: session
                };
                return { hasSession: true, saved: false };
            },
            clear: function () { state.browserEmby = null; },
            request: nativeEmbyRequest
        };
    }

    function initializeLibrary() {
        var lib = window.MediaRemoteLibrary;
        if (!lib) return;
        var adapter = embyNativeBridgeAvailable() ? createAndroidEmbyAdapter() : createBrowserEmbyAdapter();
        var storedSize = 'large';
        try {
            storedSize = lib.normalizeSize(window.localStorage.getItem('mediaRemote.library.size') || 'large');
        } catch (e) { /* storage unavailable */ }
        state.emby = lib.createEmbySessionManager({
            native: adapter,
            onChange: function (snapshot) {
                if (state.library && state.libraryOpen) state.library.onSessionChanged();
                renderLibrary();
                if (snapshot && (snapshot.status === 'expired' || snapshot.status === 'invalid') &&
                    !state.sheetOpen && state.config.embyServerUrl && !state.formConnecting) {
                    openConnectionWizard({
                        step: 3,
                        message: snapshot.error || 'Your Emby session expired. Sign in again.'
                    });
                }
            }
        });
        state.library = lib.createLibraryController({
            session: state.emby,
            size: storedSize,
            onChange: function () { renderLibrary(); }
        });
        renderLibrary();
        return state.emby.restore().then(function (snapshot) {
            renderLibrary();
            return snapshot;
        });
    }

    function handleEmbyReadyPayload(message) {
        if (!state.emby) return;
        if (message.emby && typeof message.emby === 'object') {
            var current = state.emby.getSnapshot();
            var directMatches = state.directEmbySignedIn && current && current.status === 'active' &&
                current.session &&
                normalizeEmbyBaseUrl(current.session.serverUrl) === normalizeEmbyBaseUrl(message.emby.serverUrl) &&
                String(current.session.userId) === String(message.emby.userId || '');
            if (directMatches) return; // already securely stored and validated by native direct auth
            state.emby.signInFromReceiver(message.emby).then(function (result) {
                if (state.libraryOpen) renderLibrary();
                if (!result.ok && result.code === 'SESSION_SAVE_FAILED') {
                    showToast(result.message || 'Emby session could not be stored securely.', 'error', 2600);
                }
            });
            return;
        }
        // Tokens restored by the receiver do not include an Emby login payload.
        // Keep a securely stored Emby session only if it belongs to the same user.
        var snap = state.emby.getSnapshot();
        var receiverName = message.user && typeof message.user.name === 'string' ? message.user.name : '';
        if (snap.session && receiverName && snap.session.userName && snap.session.userName !== receiverName) {
            state.emby.signOut();
        }
    }

    function sendWsRequest(type, payload, expectedTypes, timeoutMs) {
        return new Promise(function (resolve, reject) {
            if (!isConnected()) {
                reject({ code: 'OFFLINE', message: 'Connect to your PC first.' });
                return;
            }
            var id = 'r' + (++state.sequence) + '_' + Date.now().toString(36);
            var types = Array.isArray(expectedTypes) ? expectedTypes : [expectedTypes];
            var timer = window.setTimeout(function () {
                if (!state.wsRequests.has(id)) return;
                state.wsRequests.delete(id);
                reject({ code: 'TIMEOUT', message: 'No response from the PC. Check the connection and retry.' });
            }, timeoutMs || 9000);
            state.wsRequests.set(id, { resolve: resolve, reject: reject, timer: timer, types: types });
            var message = { id: id, type: type };
            if (payload) {
                for (var key in payload) {
                    if (Object.prototype.hasOwnProperty.call(payload, key)) message[key] = payload[key];
                }
            }
            try {
                state.ws.send(JSON.stringify(message));
            } catch (e) {
                window.clearTimeout(timer);
                state.wsRequests.delete(id);
                reject({ code: 'OFFLINE', message: 'Connection to the PC was lost.' });
            }
        });
    }

    function createEl(tag, className, text) {
        var node = document.createElement(tag);
        if (className) node.className = className;
        if (text !== undefined && text !== null) node.textContent = String(text);
        return node;
    }

    function svgUse(symbolId, className) {
        var svg = document.createElementNS('http://www.w3.org/2000/svg', 'svg');
        svg.setAttribute('class', className || 'icon');
        svg.setAttribute('aria-hidden', 'true');
        var use = document.createElementNS('http://www.w3.org/2000/svg', 'use');
        use.setAttribute('href', '#' + symbolId);
        svg.appendChild(use);
        return svg;
    }

    function collectionLabel(library) {
        var kind = library && library.collectionType ? library.collectionType : '';
        switch (kind) {
            case 'movies': return 'Movies';
            case 'tvshows': return 'TV Shows';
            case 'music': return 'Music';
            case 'musicvideos': return 'Music videos';
            case 'homevideos': return 'Home videos';
            case 'boxsets': return 'Collections';
            case 'books': return 'Books';
            case 'photos': return 'Photos';
            default: return library && library.type ? library.type : 'Library';
        }
    }

    function collectionIcon(library) {
        var kind = library && library.collectionType ? library.collectionType : '';
        if (kind === 'music') return 'i-audio';
        if (kind === 'tvshows' || kind === 'homevideos') return 'i-playpause';
        return 'i-library';
    }

    function librarySessionActive(snap) {
        return snap && snap.session && snap.session.status === 'active';
    }

    function renderLibrary() {
        if (!el.libraryView || !state.library) return;
        var lib = window.MediaRemoteLibrary;
        var open = state.libraryOpen === true;
        el.libraryView.hidden = !open;
        if (el.appShell) el.appShell.classList.toggle('library-open', open);
        if (!open) return;

        var snap = state.library.getState();
        var sessionSnap = snap.session || { status: 'signed-out', session: null };
        var session = sessionSnap.session;
        var view = snap.view;
        var active = librarySessionActive(snap);

        // Session info strip.
        if (el.librarySessionBar) {
            var hasMeta = !!session && !!session.serverUrl;
            el.librarySessionBar.hidden = !hasMeta;
            if (hasMeta) {
                var text = 'Signed in as ' + (session.userName || 'Emby user') + ' · ' + session.serverUrl;
                if (sessionSnap.saved === false) text += ' · not saved securely';
                el.librarySessionText.textContent = text;
            }
        }

        // Size selector.
        var sizeButtons = document.querySelectorAll('#librarySizeControl .size-btn');
        for (var s = 0; s < sizeButtons.length; s++) {
            var sizeId = sizeButtons[s].getAttribute('data-size');
            sizeButtons[s].classList.toggle('is-active', sizeId === snap.size);
            sizeButtons[s].setAttribute('aria-pressed', sizeId === snap.size ? 'true' : 'false');
        }

        // Sort selector (Name / Shuffle) and the conditional Shuffle button.
        var sortMode = snap.sortMode === 'shuffle' ? 'shuffle' : 'name';
        var sortButtons = document.querySelectorAll('#librarySortControl .sort-btn');
        for (var sb = 0; sb < sortButtons.length; sb++) {
            var sortId = sortButtons[sb].getAttribute('data-sort');
            sortButtons[sb].classList.toggle('is-active', sortId === sortMode);
            sortButtons[sb].setAttribute('aria-pressed', sortId === sortMode ? 'true' : 'false');
        }

        // Toolbar + chips belong to the collection browser.
        var browsing = view === 'browse' && !!snap.selectedLibrary;
        if (el.libraryToolbar) el.libraryToolbar.hidden = !browsing || !active;
        if (el.libraryShuffleBtn) {
            el.libraryShuffleBtn.hidden = !browsing || !active || sortMode !== 'shuffle';
            el.libraryShuffleBtn.disabled = snap.loading || snap.loadingMore;
        }
        if (browsing) {
            el.libraryEyebrow.textContent = 'Emby Library';
            el.libraryTitle.textContent = snap.selectedLibrary.name || 'Library';
            if (el.libraryChips) {
                el.libraryChips.innerHTML = '';
                for (var c = 0; c < snap.libraries.length; c++) {
                    (function (library) {
                        var chip = createEl('button', 'library-chip', library.name);
                        chip.type = 'button';
                        chip.setAttribute('role', 'tab');
                        chip.setAttribute('data-library-id', library.id);
                        var isActive = library.id === snap.selectedLibrary.id;
                        chip.classList.toggle('is-active', isActive);
                        chip.setAttribute('aria-selected', isActive ? 'true' : 'false');
                        chip.addEventListener('click', function () {
                            if (isActive) return;
                            state.library.selectLibrary(library);
                        });
                        el.libraryChips.appendChild(chip);
                    })(snap.libraries[c]);
                }
            }
        } else {
            el.libraryEyebrow.textContent = 'Emby Library';
            el.libraryTitle.textContent = 'Select from Library';
        }

        function hideAllContent() {
            if (el.libraryLibraries) el.libraryLibraries.hidden = true;
            if (el.libraryCrumbs) el.libraryCrumbs.hidden = true;
            if (el.libraryGridWrap) el.libraryGridWrap.hidden = true;
            if (el.libraryFooter) el.libraryFooter.hidden = true;
            if (el.libraryState) el.libraryState.hidden = true;
        }

        function showState(options) {
            // options: title, message, spinner, primaryLabel, primaryAction, retry, icon
            if (el.libraryState) el.libraryState.hidden = false;
            if (el.libraryStateSpinner) el.libraryStateSpinner.hidden = !options.spinner;
            if (el.libraryStateIcon) {
                el.libraryStateIcon.hidden = !!options.spinner;
                el.libraryStateIcon.setAttribute('data-kind', options.kind || 'info');
            }
            el.libraryStateTitle.textContent = options.title || '';
            el.libraryStateMessage.textContent = options.message || '';
            state.libraryStateAction = '';
            if (el.libraryStatePrimaryBtn) {
                if (options.primaryLabel) {
                    el.libraryStatePrimaryBtn.hidden = false;
                    el.libraryStatePrimaryBtn.textContent = options.primaryLabel;
                    state.libraryStateAction = options.primaryAction || '';
                } else {
                    el.libraryStatePrimaryBtn.hidden = true;
                }
            }
            if (el.libraryStateRetryBtn) el.libraryStateRetryBtn.hidden = !options.retry;
        }

        if (!active) {
            hideAllContent();
            var status = sessionSnap.status || 'signed-out';
            if (status === 'checking') {
                showState({
                    title: 'Checking Emby session…',
                    message: 'Restoring your saved Emby connection.',
                    spinner: true
                });
                return;
            }
            if (status === 'offline') {
                showState({
                    title: 'Emby server unreachable',
                    message: sessionSnap.error || 'Cannot reach the Emby server. Check the network connection and retry.',
                    primaryLabel: 'Retry connection',
                    primaryAction: 'retry-session',
                    retry: false,
                    kind: 'warning'
                });
                return;
            }
            if (status === 'expired') {
                showState({
                    title: 'Emby session expired',
                    message: sessionSnap.error || 'Your Emby session expired. Sign in again to continue.',
                    primaryLabel: 'Sign in with Emby',
                    primaryAction: 'signin',
                    kind: 'warning'
                });
                return;
            }
            if (status === 'invalid') {
                showState({
                    title: 'Emby session invalid',
                    message: sessionSnap.error || 'Sign in again with your Emby account.',
                    primaryLabel: 'Sign in with Emby',
                    primaryAction: 'signin',
                    kind: 'warning'
                });
                return;
            }
            var hasHost = !!state.config.host;
            showState({
                title: 'Sign in to browse your Emby library',
                message: hasHost
                    ? 'Connect with your Emby username and password. The password is never saved on the phone; an authenticated Emby session token is stored securely on this device.'
                    : 'Connect to your Windows PC and Emby account first, then select from your libraries.',
                primaryLabel: hasHost ? 'Sign in with Emby' : 'Connect to PC',
                primaryAction: 'signin',
                kind: 'info'
            });
            return;
        }

        if (view === 'libraries') {
            if (el.libraryCrumbs) el.libraryCrumbs.hidden = true;
            if (el.libraryGridWrap) el.libraryGridWrap.hidden = true;
            if (el.libraryFooter) el.libraryFooter.hidden = true;
            if (snap.loading) {
                if (el.libraryLibraries) el.libraryLibraries.hidden = true;
                showState({ title: 'Loading your Emby libraries…', message: '', spinner: true });
                return;
            }
            if (snap.error) {
                if (el.libraryLibraries) el.libraryLibraries.hidden = true;
                showState({
                    title: 'Could not load libraries',
                    message: snap.error.message || 'The Emby libraries could not be loaded.',
                    retry: true,
                    kind: 'error'
                });
                return;
            }
            if (!snap.libraries.length) {
                if (el.libraryLibraries) el.libraryLibraries.hidden = true;
                showState({
                    title: 'No libraries found',
                    message: 'This Emby user has no available libraries on the server.',
                    retry: true,
                    kind: 'info'
                });
                return;
            }
            if (el.libraryState) el.libraryState.hidden = true;
            if (el.libraryLibraries) {
                el.libraryLibraries.hidden = false;
                renderLibraryList(snap.libraries);
            }
            return;
        }

        // Browse view (selected library / nested folders, seasons and episodes).
        if (el.libraryLibraries) el.libraryLibraries.hidden = true;
        renderLibraryCrumbs(snap);
        if (snap.loading && snap.items.length === 0) {
            state.libraryGridKey = '';
            if (el.libraryGrid) el.libraryGrid.innerHTML = '';
            if (el.libraryGridWrap) el.libraryGridWrap.hidden = true;
            if (el.libraryFooter) el.libraryFooter.hidden = true;
            var node = snap.path.length ? snap.path[snap.path.length - 1] : null;
            var loadingName = (node && node.name) || 'library';
            showState({
                title: (snap.sortMode === 'shuffle' ? 'Shuffling ' : 'Loading ') + loadingName + '…',
                message: '',
                spinner: true
            });
            return;
        }
        if (snap.error) {
            if (el.libraryGridWrap) el.libraryGridWrap.hidden = true;
            if (el.libraryFooter) el.libraryFooter.hidden = true;
            showState({
                title: 'Could not load items',
                message: snap.error.message || 'The library items could not be loaded.',
                retry: true,
                kind: 'error'
            });
            return;
        }
        if (!snap.items.length) {
            if (el.libraryGridWrap) el.libraryGridWrap.hidden = true;
            if (el.libraryFooter) el.libraryFooter.hidden = true;
            showState({
                title: 'Nothing here yet',
                message: 'This folder does not contain any playable or browsable media.',
                kind: 'info'
            });
            return;
        }
        if (el.libraryState) el.libraryState.hidden = true;
        if (el.libraryGridWrap) el.libraryGridWrap.hidden = false;
        if (el.libraryFooter) el.libraryFooter.hidden = false;
        renderLibraryGrid(snap);
        if (el.libraryFooterText) {
            el.libraryFooterText.textContent = 'Showing ' + snap.items.length + ' of ' + snap.total + ' item' + (snap.total === 1 ? '' : 's');
        }
        if (el.libraryLoadMoreBtn) {
            el.libraryLoadMoreBtn.hidden = !snap.hasMore;
            el.libraryLoadMoreBtn.disabled = snap.loadingMore;
            el.libraryLoadMoreBtn.textContent = snap.loadingMore ? 'Loading…' : 'Load more';
        }
    }

    function renderLibraryList(libraries) {
        if (!el.libraryLibraries) return;
        var lib = window.MediaRemoteLibrary;
        el.libraryLibraries.innerHTML = '';
        for (var i = 0; i < libraries.length; i++) {
            (function (library) {
                var card = createEl('button', 'library-card');
                card.type = 'button';
                card.setAttribute('role', 'listitem');
                card.setAttribute('data-library-id', library.id);
                var iconWrap = createEl('span', 'library-card-icon');
                iconWrap.appendChild(svgUse(collectionIcon(library), 'icon'));
                card.appendChild(iconWrap);
                var copy = createEl('span', 'library-card-copy');
                copy.appendChild(createEl('strong', 'library-card-name', library.name));
                var count = library.childCount > 0 ? ' · ' + library.childCount + ' items' : '';
                copy.appendChild(createEl('span', 'library-card-meta', collectionLabel(library) + count));
                card.appendChild(copy);
                card.appendChild(svgUse('i-forward', 'icon library-card-arrow'));
                card.addEventListener('click', function () {
                    state.library.selectLibrary(library);
                });
                el.libraryLibraries.appendChild(card);
            })(libraries[i]);
        }
    }

    function renderLibraryCrumbs(snap) {
        if (!el.libraryCrumbs) return;
        el.libraryCrumbs.innerHTML = '';
        el.libraryCrumbs.hidden = false;
        var root = createEl('button', 'library-crumb library-crumb-link', 'Libraries');
        root.type = 'button';
        root.addEventListener('click', function () {
            navigateLibraryToRoot();
        });
        el.libraryCrumbs.appendChild(root);
        var path = snap.path || [];
        for (var i = 0; i < path.length; i++) {
            el.libraryCrumbs.appendChild(createEl('span', 'library-crumb-sep', '›'));
            var node = path[i];
            if (i === path.length - 1) {
                var current = createEl('span', 'library-crumb library-crumb-current', node.name || 'Library');
                current.setAttribute('aria-current', 'page');
                el.libraryCrumbs.appendChild(current);
            } else {
                (function (targetIndex) {
                    var btn = createEl('button', 'library-crumb library-crumb-link', node.name || 'Library');
                    btn.type = 'button';
                    btn.addEventListener('click', function () {
                        navigateLibraryToIndex(targetIndex);
                    });
                    el.libraryCrumbs.appendChild(btn);
                })(i);
            }
        }
    }

    async function navigateLibraryToRoot() {
        var snap = state.library.getState();
        while (snap.view === 'browse') {
            await state.library.goBack();
            snap = state.library.getState();
        }
        renderLibrary();
    }

    async function navigateLibraryToIndex(index) {
        var snap = state.library.getState();
        var guard = 0;
        while (snap.view === 'browse' && snap.path.length > index + 1 && guard++ < 12) {
            await state.library.goBack();
            snap = state.library.getState();
        }
        renderLibrary();
    }

    function renderLibraryGrid(snap) {
        if (!el.libraryGrid) return;
        var lib = window.MediaRemoteLibrary;
        var kind = lib.libraryKind(snap.selectedLibrary);
        var pathKey = (snap.path || []).map(function (p) { return p.id; }).join('/');
        var key = pathKey + '|' + snap.size + '|' + (snap.sortMode || 'name') + '|' +
            (snap.orderVersion || 0) + '|' + (state.libraryArtworkRevision || 0);
        if (state.libraryGridKey !== key) {
            el.libraryGrid.innerHTML = '';
            el.libraryGrid.scrollTop = 0;
            state.libraryGridKey = key;
        }
        var existing = el.libraryGrid.querySelectorAll('.media-tile').length;
        if (existing > snap.items.length) {
            el.libraryGrid.innerHTML = '';
            existing = 0;
        }
        for (var i = existing; i < snap.items.length; i++) {
            el.libraryGrid.appendChild(buildMediaTile(snap.items[i], snap.size, kind));
        }
        applyLibraryGridLayout(snap);
    }

    function buildMediaTile(item, size, containerKind) {
        var lib = window.MediaRemoteLibrary;
        var tile = createEl('button', 'media-tile');
        tile.type = 'button';
        tile.setAttribute('role', 'listitem');
        tile.setAttribute('data-item-id', item.id);
        tile.setAttribute('data-item-type', item.typeLower || 'item');
        tile.setAttribute('data-folder', item.isFolder ? 'true' : 'false');
        tile.setAttribute('aria-label', item.name + (item.isFolder ? ', open' : ', play'));
        if (item.isFolder) tile.classList.add('is-folder');

        var art = createEl('div', 'media-art');
        art.style.aspectRatio = String(lib.getAspectRatio(item, containerKind));
        var baseWidth = size === 'extra-large' ? 560 : (size === 'medium' ? 280 : 380);
        var candidates = lib.getArtworkCandidates(item);
        function showArtworkPlaceholder() {
            art.classList.add('is-fallback');
            var placeholder = createEl('span', 'media-fallback-glyph');
            var iconId = item.isAudio ? 'i-audio' : (item.isFolder ? 'i-library' : 'i-playpause');
            placeholder.appendChild(svgUse(iconId, 'icon media-fallback-icon'));
            art.appendChild(placeholder);
        }
        if (candidates.length) {
            var img = document.createElement('img');
            img.className = 'media-art-img';
            img.setAttribute('decoding', 'async');
            img.alt = '';
            var usingNativeArtwork = !!(window.AndroidRemote &&
                typeof window.AndroidRemote.getEmbyImage === 'function');
            var candidateIndex = 0;
            var activeSeq = 0;
            var proxyTriedForCandidate = false;
            var finishWithPlaceholder = function () {
                activeSeq++;
                if (img.parentNode) img.parentNode.removeChild(img);
                showArtworkPlaceholder();
            };
            var failCandidate = function (seq, allowProxy) {
                if (seq !== activeSeq) return;
                activeSeq++;
                if (allowProxy && usingNativeArtwork && !proxyTriedForCandidate) {
                    proxyTriedForCandidate = true;
                    tryCandidate();
                    return;
                }
                proxyTriedForCandidate = false;
                candidateIndex++;
                if (candidateIndex >= candidates.length) {
                    finishWithPlaceholder();
                } else {
                    tryCandidate();
                }
            };
            var tryCandidate = function () {
                if (candidateIndex >= candidates.length) {
                    finishWithPlaceholder();
                    return;
                }
                var candidate = candidates[candidateIndex];
                var width = candidate.type === 'Backdrop'
                    ? Math.min(960, Math.round(baseWidth * 1.6))
                    : baseWidth;
                var seq = ++activeSeq;
                img.classList.remove('is-loaded');
                img.onerror = function () { failCandidate(seq, true); };
                if (usingNativeArtwork && !proxyTriedForCandidate) {
                    // Primary path: fetch through the native authenticated bridge
                    // and display as a data URL. The token never enters JS/DOM.
                    nativeEmbyImage(candidate.itemId || item.id, candidate.type,
                        candidate.tag, candidate.index || 0, width).then(function (result) {
                        if (seq !== activeSeq) return;
                        if (result && result.ok && result.dataUrl) {
                            img.src = result.dataUrl;
                            return;
                        }
                        var transient = !result || result.status <= 0 || result.status >= 500;
                        failCandidate(seq, transient);
                    });
                    return;
                }
                var artworkUrl = lib.buildImageProxyUrl(item.id, candidate, width);
                if (state.libraryArtworkRevision > 0) {
                    artworkUrl += (artworkUrl.indexOf('?') >= 0 ? '&' : '?') + 'rev=' + state.libraryArtworkRevision;
                }
                img.src = artworkUrl;
            };
            img.addEventListener('load', function () {
                if (img.naturalWidth > 0) img.classList.add('is-loaded');
            });
            tryCandidate();
            art.appendChild(img);
        } else {
            showArtworkPlaceholder();
        }

        if (item.isFolder) {
            var folderBadge = createEl('span', 'media-badge', item.childCount > 0 ? String(item.childCount) : '›');
            art.appendChild(folderBadge);
        } else {
            var playBadge = createEl('span', 'media-play-badge');
            playBadge.appendChild(svgUse('i-playpause', 'icon'));
            art.appendChild(playBadge);
        }
        tile.appendChild(art);
        tile.appendChild(createEl('div', 'media-title', item.name));
        var meta = lib.itemMetaLine(item);
        if (meta) tile.appendChild(createEl('div', 'media-meta', meta));
        return tile;
    }

    function applyLibraryGridLayout(snap) {
        if (!el.libraryGrid || !el.libraryGridWrap) return;
        var lib = window.MediaRemoteLibrary;
        var width = el.libraryGridWrap.clientWidth;
        if (!width || width < 80) {
            var shellPad = 32;
            width = Math.max(240, (el.libraryGrid.parentNode && el.libraryGrid.parentNode.clientWidth) ||
                window.innerWidth - shellPad);
        }
        var height = el.libraryGridWrap.clientHeight;
        if (!height || height < 80) height = Math.max(220, Math.floor(window.innerHeight * 0.58));
        var kind = lib.libraryKind(snap.selectedLibrary);
        var node = snap.path && snap.path.length ? snap.path[snap.path.length - 1] : null;
        var aspect = lib.getContainerAspect(snap.items, kind, node);
        var metrics = lib.computeGridMetrics(width, height, snap.size, aspect);
        el.libraryGrid.style.gridTemplateColumns = 'repeat(' + metrics.columns + ', minmax(0, 1fr))';
        el.libraryGrid.style.gap = metrics.gap + 'px';
        el.libraryGrid.style.maxHeight = Math.min(height, metrics.gridMaxHeight) + 'px';
        el.libraryGrid.style.setProperty('--art-aspect', String(metrics.aspectRatio));
        el.libraryGrid.style.setProperty('--tile-caption-h', metrics.captionHeight + 'px');
        el.libraryGrid.setAttribute('data-size', metrics.size);
        el.libraryGrid.setAttribute('data-columns', String(metrics.columns));
        el.libraryGrid.setAttribute('data-visible-rows', String(metrics.visibleRows));
        el.libraryGrid.setAttribute('data-tile-width', String(metrics.tileWidth));
        // Older WebViews without CSS aspect-ratio support still need a real
        // artwork box height so loaded posters are visible.
        if (typeof window.CSS === 'undefined' || typeof window.CSS.supports !== 'function' ||
            !window.CSS.supports('aspect-ratio', '1 / 1')) {
            var arts = el.libraryGrid.querySelectorAll('.media-art');
            for (var a = 0; a < arts.length; a++) {
                arts[a].style.height = metrics.artworkHeight + 'px';
            }
        }
    }

    function scheduleLibraryLayout() {
        if (!state.libraryOpen) return;
        if (state.libraryLayoutTimer) window.clearTimeout(state.libraryLayoutTimer);
        state.libraryLayoutTimer = window.setTimeout(function () {
            state.libraryLayoutTimer = null;
            renderLibrary();
        }, 120);
    }

    function handleLibraryBack() {
        if (!state.library) return;
        if (!state.libraryOpen) return;
        state.library.goBack().then(function (result) {
            if (result === 'exit') closeLibraryView();
            else renderLibrary();
        }).catch(function () { renderLibrary(); });
    }

    function refreshOverlayBridge() {
        setOverlayBridge(state.sheetOpen === true || state.touchpad.open === true ||
            state.libraryOpen === true || state.playerSheetOpen === true ||
            state.settingsSheetOpen === true);
    }

    function openLibraryView() {
        if (state.sheetOpen) closeSheet();
        if (state.settingsSheetOpen) closeSettingsSheet();
        state.libraryOpen = true;
        renderLibrary();
        refreshOverlayBridge();
        syncLiveBackground();
        if (state.library) {
            var snap = state.library.getState();
            if (!snap.session || snap.session.status === 'signed-out') {
                state.emby.restore().then(function () {
                    if (state.emby.status() === 'active') return state.library.open();
                }).then(function () { renderLibrary(); });
            } else {
                state.library.open().then(function () { renderLibrary(); });
            }
        }
    }

    function closeLibraryView() {
        state.libraryOpen = false;
        renderLibrary();
        refreshOverlayBridge();
        syncLiveBackground();
    }

    function isNativePlayableVideo(item) {
        if (!item || item.isFolder === true) return false;
        var mediaType = String(item.mediaType || '').toLowerCase();
        var type = String(item.type || '').toLowerCase();
        if (mediaType === 'audio' || type === 'audio' || type === 'musicalbum' || type === 'musicartist') return false;
        if (mediaType === 'video') return true;
        return type === 'movie' || type === 'episode' || type === 'musicvideo' ||
            type === 'video' || type === 'homevideo' || type === 'trailer';
    }

    function playLibraryItem(item, queueItemIds) {
        if (!item || !item.id) return;
        var queue = Array.isArray(queueItemIds) && queueItemIds.length ? queueItemIds : [item.id];
        if (isNativePlayableVideo(item) &&
            window.AndroidRemote && typeof window.AndroidRemote.openPlayer === 'function') {
            if (navigator.vibrate) {
                try { navigator.vibrate(8); } catch (e) { /* ignore */ }
            }
            try {
                window.AndroidRemote.openPlayer(item.id, JSON.stringify(queue), item.name || item.title || '');
                return;
            } catch (e) { /* fall back to Windows receiver playback */ }
        }
        if (!isConnected()) {
            showToast('Connect to your PC to play media in the external player.', 'error', 2200);
            return;
        }
        if (navigator.vibrate) {
            try { navigator.vibrate(8); } catch (e) { /* ignore */ }
        }
        showToast('Starting ' + (item.name || 'media') + '…', 'info', 1200);
        sendWsRequest('playItem', {
            itemId: item.id,
            queueItemIds: Array.isArray(queueItemIds) ? queueItemIds : [item.id]
        }, 'playItemResult', 14000).then(function (message) {
            if (message.ok) {
                showToast('Playing: ' + (item.name || 'media'), 'ok', 1600);
            } else {
                var text = (typeof message.message === 'string' && message.message) ||
                    ERROR_TEXT[message.code] || 'Could not start playback on the PC.';
                showToast(text, 'error', 3200);
            }
        }).catch(function (error) {
            var text = (error && error.code === 'OFFLINE')
                ? 'Connect to your PC to play media.'
                : ((error && error.message) || 'Could not send the play request to the PC.');
            showToast(text, 'error', 2800);
        });
    }

    // ---------------------------------------------------------------------
    // External player settings sheet
    // ---------------------------------------------------------------------

    function playerDraftFromConfig(config) {
        var paths = {};
        var players = config && Array.isArray(config.players) ? config.players : [];
        for (var i = 0; i < players.length; i++) {
            var p = players[i];
            paths[p.id] = p.executable || p.detectedExecutable || '';
        }
        return {
            enabled: config ? config.enabled === true : false,
            preferredPlayer: config && config.preferredPlayer ? config.preferredPlayer : 'PotPlayer',
            paths: paths
        };
    }

    function showPlayerStatus(kind, text) {
        if (!el.playerSheetStatus) return;
        if (!text) {
            el.playerSheetStatus.hidden = true;
            el.playerSheetStatus.textContent = '';
            return;
        }
        el.playerSheetStatus.hidden = false;
        el.playerSheetStatus.setAttribute('data-state', kind || 'info');
        el.playerSheetStatus.textContent = text;
    }

    function openPlayerSheet() {
        if (state.playerSheetOpen) return;
        if (state.sheetOpen) closeSheet();
        state.playerSheetOpen = true;
        el.playerBackdrop.hidden = false;
        document.body.classList.add('sheet-open');
        refreshOverlayBridge();
        window.requestAnimationFrame(function () {
            if (state.playerSheetOpen) el.playerBackdrop.classList.add('is-open');
        });
        requestPlayerConfiguration(true);
    }

    function closePlayerSheet() {
        if (!state.playerSheetOpen) return;
        state.playerSheetOpen = false;
        el.playerBackdrop.classList.remove('is-open');
        if (!state.sheetOpen) document.body.classList.remove('sheet-open');
        refreshOverlayBridge();
        window.setTimeout(function () {
            if (!state.playerSheetOpen) el.playerBackdrop.hidden = true;
        }, 230);
    }

    function requestPlayerConfiguration(showSpinner) {
        if (showSpinner) {
            state.playerConfigBusy = true;
            if (el.playerSheetBody) {
                el.playerSheetBody.innerHTML = '';
                el.playerSheetBody.appendChild(createEl('div', 'player-sheet-loading', 'Loading external player settings…'));
            }
        }
        return sendWsRequest('playerSettings', {}, 'playerSettings', 7000).then(function (message) {
            state.playerConfigBusy = false;
            if (!message.ok) {
                showPlayerStatus('error', message.message || ERROR_TEXT[message.code] || 'Could not load external player settings.');
                if (el.playerSheetBody) el.playerSheetBody.innerHTML = '';
                return;
            }
            state.playerConfig = window.MediaRemoteLibrary.normalizePlayerConfiguration(message.player);
            state.playerDraft = playerDraftFromConfig(state.playerConfig);
            renderPlayerSheet();
            showPlayerStatus('info', state.playerConfig.message || '');
        }).catch(function (error) {
            state.playerConfigBusy = false;
            showPlayerStatus('error', (error && error.message) || 'Could not reach the PC. Check the connection and retry.');
            if (el.playerSheetBody) el.playerSheetBody.innerHTML = '';
        });
    }

    function renderPlayerSheet() {
        if (!el.playerSheetBody || !state.playerConfig || !state.playerDraft) return;
        var config = state.playerConfig;
        var draft = state.playerDraft;
        var lib = window.MediaRemoteLibrary;
        el.playerSheetBody.innerHTML = '';

        // Enable external player toggle.
        var enableRow = createEl('label', 'player-toggle-row');
        var enableCopy = createEl('span', 'player-toggle-copy');
        enableCopy.appendChild(createEl('strong', '', 'Enable External Player'));
        enableCopy.appendChild(createEl('span', 'field-help', 'Use the selected external player for videos and audio selected from the Emby library.'));
        enableRow.appendChild(enableCopy);
        var enableInput = document.createElement('input');
        enableInput.type = 'checkbox';
        enableInput.id = 'playerEnabledToggle';
        enableInput.className = 'player-toggle-input';
        enableInput.checked = draft.enabled === true;
        enableInput.addEventListener('change', function () {
            draft.enabled = enableInput.checked;
            var blocked = lib.enableBlockReason(config, draft.preferredPlayer, draft.enabled);
            showPlayerStatus(blocked ? 'error' : 'info', blocked || '');
        });
        enableRow.appendChild(enableInput);
        el.playerSheetBody.appendChild(enableRow);

        var selected = lib.findPlayer(config, draft.preferredPlayer) ||
            (config.players.length ? config.players[0] : null);
        if (!selected) {
            el.playerSheetBody.appendChild(createEl('p', 'field-help', 'No external player options are available.'));
            return;
        }
        draft.preferredPlayer = selected.id;

        var list = createEl('div', 'player-options');
        for (var i = 0; i < config.players.length; i++) {
            (function (player) {
                var active = player.id === selected.id;
                var card = createEl('div', 'player-option' + (active ? ' is-selected' : ''));
                card.setAttribute('data-player-id', player.id);

                var selectRow = createEl('button', 'player-option-select');
                selectRow.type = 'button';
                selectRow.setAttribute('aria-pressed', active ? 'true' : 'false');
                var radio = createEl('span', 'player-option-radio' + (active ? ' is-on' : ''));
                selectRow.appendChild(radio);
                var nameWrap = createEl('span', 'player-option-name-wrap');
                nameWrap.appendChild(createEl('strong', 'player-option-name', player.name));
                if (player.recommended) {
                    nameWrap.appendChild(createEl('span', 'player-badge', 'Recommended'));
                }
                selectRow.appendChild(nameWrap);
                var availability = player.available
                    ? (player.executable ? 'Configured' : 'Detected')
                    : 'Not installed';
                selectRow.appendChild(createEl('span',
                    'player-option-status' + (player.available ? ' is-available' : ' is-missing'),
                    availability));
                selectRow.addEventListener('click', function () {
                    if (draft.preferredPlayer === player.id) return;
                    draft.preferredPlayer = player.id;
                    if (!draft.paths[player.id]) {
                        draft.paths[player.id] = player.executable || player.detectedExecutable || '';
                    }
                    renderPlayerSheet();
                    var blocked = lib.enableBlockReason(config, draft.preferredPlayer, draft.enabled);
                    showPlayerStatus(blocked ? 'error' : 'info', blocked || '');
                });
                card.appendChild(selectRow);
                card.appendChild(createEl('div', 'player-option-note', player.note || ''));
                list.appendChild(card);
            })(config.players[i]);
        }
        el.playerSheetBody.appendChild(list);

        // Detail panel for the selected player.
        var detail = createEl('div', 'player-detail');
        if (selected.recommended || selected.id.toLowerCase() === 'potplayer') {
            var downloadRow = createEl('div', 'player-download-row');
            downloadRow.appendChild(createEl('span', 'player-download-copy',
                'Official website: potplayer.tv'));
            var downloadBtn = createEl('button', 'btn btn-secondary player-download-btn');
            downloadBtn.type = 'button';
            downloadBtn.textContent = 'Download PotPlayer';
            downloadBtn.addEventListener('click', function () {
                openExternalPlayerUrl(config.recommendedDownloadUrl || lib.POTPLAYER_URL);
            });
            downloadRow.appendChild(downloadBtn);
            detail.appendChild(downloadRow);
            if (!selected.available) {
                detail.appendChild(createEl('p', 'player-warning',
                    'PotPlayer is not installed on this PC. Install PotPlayer from potplayer.tv or enter its executable path below before enabling the external player.'));
            }
        }
        var detectedText = selected.detectedExecutable
            ? 'Detected automatically: ' + selected.detectedExecutable
            : 'Automatic detection did not find this player on the PC.';
        detail.appendChild(createEl('div', 'player-detected', detectedText));

        var pathLabel = createEl('label', 'field player-path-field');
        pathLabel.appendChild(createEl('span', '', 'Executable path (manual override)'));
        var pathInput = document.createElement('input');
        pathInput.type = 'text';
        pathInput.id = 'playerPathInput';
        pathInput.setAttribute('autocapitalize', 'off');
        pathInput.setAttribute('autocorrect', 'off');
        pathInput.setAttribute('spellcheck', 'false');
        pathInput.setAttribute('maxlength', '520');
        pathInput.placeholder = selected.recommended || selected.id.toLowerCase() === 'potplayer'
            ? 'C:\\Program Files\\DAUM\\PotPlayer\\PotPlayerMini64.exe'
            : 'Full path to the player executable';
        pathInput.value = draft.paths[selected.id] || '';
        pathInput.addEventListener('input', function () {
            draft.paths[selected.id] = pathInput.value;
        });
        pathLabel.appendChild(pathInput);
        detail.appendChild(pathLabel);
        detail.appendChild(createEl('p', 'field-help',
            'Leave empty to use automatic detection. PotPlayer reuses an existing window when switching items; other players follow their configured launch behavior.'));
        el.playerSheetBody.appendChild(detail);

        if (el.playerSaveBtn) {
            el.playerSaveBtn.disabled = false;
            el.playerSaveBtn.textContent = 'Save';
        }
    }

    function buildPlayerSettingsPayload() {
        var draft = state.playerDraft || {};
        var settings = {
            enabled: draft.enabled === true,
            preferredPlayer: draft.preferredPlayer || 'PotPlayer'
        };
        var paths = draft.paths || {};
        var id = settings.preferredPlayer;
        var value = String(paths[id] || '').trim();
        if (id === 'PotPlayer') settings.potPlayerExecutable = value;
        else if (id === 'Vlc') settings.vlcExecutable = value;
        else if (id === 'Mpv') settings.mpvExecutable = value;
        else if (id === 'MpcHc') settings.mpcHcExecutable = value;
        else if (id === 'Custom') settings.customExecutable = value;
        return settings;
    }

    function savePlayerConfiguration() {
        if (!state.playerConfig || !state.playerDraft) return;
        var lib = window.MediaRemoteLibrary;
        var blocked = lib.enableBlockReason(state.playerConfig,
            state.playerDraft.preferredPlayer, state.playerDraft.enabled);
        if (blocked) {
            showPlayerStatus('error', blocked);
            showToast(blocked, 'error', 3200);
            return;
        }
        var settings = buildPlayerSettingsPayload();
        if (el.playerSaveBtn) {
            el.playerSaveBtn.disabled = true;
            el.playerSaveBtn.textContent = 'Saving…';
        }
        showPlayerStatus('pending', 'Saving external player settings…');
        sendWsRequest('setPlayerSettings', { settings: settings }, 'playerSettings', 9000)
            .then(function (message) {
                if (el.playerSaveBtn) {
                    el.playerSaveBtn.disabled = false;
                    el.playerSaveBtn.textContent = 'Save';
                }
                if (!message.ok) {
                    var text = (typeof message.message === 'string' && message.message) ||
                        ERROR_TEXT[message.code] || 'Could not save external player settings.';
                    showPlayerStatus('error', text);
                    showToast(text, 'error', 3200);
                    return;
                }
                state.playerConfig = lib.normalizePlayerConfiguration(message.player);
                state.playerDraft = playerDraftFromConfig(state.playerConfig);
                renderPlayerSheet();
                var selected = lib.findPlayer(state.playerConfig, state.playerDraft.preferredPlayer);
                var name = selected ? selected.name : 'External player';
                showPlayerStatus('ok', state.playerConfig.enabled
                    ? 'External player enabled: ' + name
                    : 'External player disabled');
                showToast('External player settings saved', 'ok', 1400);
            }).catch(function (error) {
                if (el.playerSaveBtn) {
                    el.playerSaveBtn.disabled = false;
                    el.playerSaveBtn.textContent = 'Save';
                }
                var text = (error && error.message) || 'Could not reach the PC to save settings.';
                showPlayerStatus('error', text);
                showToast(text, 'error', 2800);
            });
    }

    function openExternalPlayerUrl(url) {
        var lib = window.MediaRemoteLibrary;
        // Only the official PotPlayer website may be opened from this control.
        var target = (lib && lib.POTPLAYER_URL) || 'https://potplayer.tv/';
        if (window.AndroidRemote && typeof window.AndroidRemote.openExternalUrl === 'function') {
            try { window.AndroidRemote.openExternalUrl(target); return; } catch (e) { /* fall through */ }
        }
        try { window.open(target, '_blank', 'noopener'); } catch (e) { /* ignore */ }
    }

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
        refreshOverlayBridge();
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
        refreshOverlayBridge();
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
        el.settingsBtn.addEventListener('click', function () {
            openSettingsSheet();
        });
        if (el.closeSettingsBtn) el.closeSettingsBtn.addEventListener('click', closeSettingsSheet);
        if (el.refreshEmbyLibraryBtn) {
            el.refreshEmbyLibraryBtn.addEventListener('click', function () {
                if (!state.libraryRefresh) {
                    showToast('Emby library refresh is not available on this device.', 'error', 2200);
                    return;
                }
                var current = state.libraryRefresh.getState();
                if (current && current.running) return;
                state.libraryRefresh.start();
            });
        }
        if (el.settingsBackdrop) {
            el.settingsBackdrop.addEventListener('click', function (event) {
                if (event.target === el.settingsBackdrop) closeSettingsSheet();
            });
        }
        if (el.openConnectionSettingsBtn) {
            el.openConnectionSettingsBtn.addEventListener('click', function () {
                closeSettingsSheet();
                openConnectionWizard({ step: state.config.embyServerUrl ? 3 : 1 });
            });
        }
        if (el.liveVideoEnabledToggle) {
            el.liveVideoEnabledToggle.addEventListener('change', function () {
                if (!state.liveBg) return;
                if (typeof state.liveBg.setEnabled === 'function') state.liveBg.setEnabled(el.liveVideoEnabledToggle.checked === true);
                renderAppearanceSettings();
            });
        }
        if (el.glassOpacitySlider) {
            var onOpacityInput = function () {
                if (!state.liveBg) return;
                var opacity = state.liveBg.setOpacity(el.glassOpacitySlider.value);
                if (el.glassOpacityValue) el.glassOpacityValue.textContent = Math.round(opacity * 100) + '%';
            };
            el.glassOpacitySlider.addEventListener('input', onOpacityInput);
            el.glassOpacitySlider.addEventListener('change', onOpacityInput);
        }
        el.statusPill.addEventListener('click', function () {
            if (state.authFailed) {
                openConnectionWizard({
                    step: state.config.embyServerUrl ? 3 : 1,
                    message: state.authError
                });
            } else if (state.wsState === 'connected' || !state.config.host) {
                openConnectionWizard({ step: 1 });
            } else {
                reconnectNow();
            }
        });
        el.closeSheetBtn.addEventListener('click', closeSheet);
        el.sheetBackdrop.addEventListener('click', function (event) {
            if (event.target === el.sheetBackdrop) closeSheet();
        });
        el.connectForm.addEventListener('submit', onSubmitConnect);
        if (el.connStep1PrevBtn) el.connStep1PrevBtn.addEventListener('click', closeSheet);
        if (el.connSkipBtn) el.connSkipBtn.addEventListener('click', function () {
            hideTestResult();
            showWizardStep(2);
        });
        if (el.connStep2PrevBtn) el.connStep2PrevBtn.addEventListener('click', function () {
            showWizardStep(1);
        });
        if (el.manualConnectBtn) el.manualConnectBtn.addEventListener('click', onManualConnect);
        if (el.manualServerInput) {
            el.manualServerInput.addEventListener('keydown', function (event) {
                if (event.key === 'Enter') {
                    event.preventDefault();
                    onManualConnect();
                }
            });
            el.manualServerInput.addEventListener('input', function () {
                showConnError(el.manualServerError, '');
            });
        }
        if (el.connStep3PrevBtn) el.connStep3PrevBtn.addEventListener('click', function () {
            if (state.formConnecting) return;
            hideTestResult();
            showWizardStep(state.wizardLoginBackStep === 2 ? 2 : 1);
        });
        el.disconnectBtn.addEventListener('click', function () {
            disconnect(true);
            openConnectionWizard({ step: 1 });
        });
        el.targetRefresh.addEventListener('click', requestStatus);
        if (el.mouseModeBtn) el.mouseModeBtn.addEventListener('click', enterTouchpad);
        if (el.playerSettingsBtn) el.playerSettingsBtn.addEventListener('click', openPlayerSheet);
        bindTouchpad();
        bindLibraryUi();

        // Hide stale test feedback while editing login fields.
        [el.usernameInput, el.passwordInput].forEach(function (input) {
            if (!input) return;
            input.addEventListener('input', function () {
                if (el.testResult && !el.testResult.hidden) hideTestResult();
            });
        });

        document.addEventListener('keydown', function (event) {
            if (event.key !== 'Escape') return;
            if (state.settingsSheetOpen) closeSettingsSheet();
            else if (state.playerSheetOpen) closePlayerSheet();
            else if (state.sheetOpen) closeSheet();
        });

        window.addEventListener('online', function () {
            if (!state.manualDisconnect && !state.authFailed && state.config.host && !isConnected()) {
                state.reconnectAttempt = 0;
                if (state.reconnectTimer) state.reconnectTimer = clearTimer(state.reconnectTimer);
                connect();
            }
        });

        document.addEventListener('visibilitychange', function () {
            state.appVisible = document.visibilityState !== 'hidden';
            if (document.visibilityState === 'hidden' && state.touchpad.open) {
                releaseTouchpadDrag(true);
                resetTouchpadState();
            }
            syncLiveBackground();
            if (document.visibilityState === 'visible' && !state.manualDisconnect && !state.authFailed &&
                state.config.host && !isConnected() && state.wsState !== 'connecting') {
                state.reconnectAttempt = 0;
                if (state.reconnectTimer) state.reconnectTimer = clearTimer(state.reconnectTimer);
                connect();
            }
        });

        window.addEventListener('beforeunload', function () {
            if (state.liveBg) {
                try { state.liveBg.destroy(); } catch (e) { /* ignore */ }
            }
            if (state.touchpad.open) {
                releaseTouchpadDrag(true);
            }
            if (state.ws) {
                try { state.ws.close(); } catch (e) { /* ignore */ }
            }
        });

        // Android lifecycle bridge (MainActivity onPause/onResume): stop
        // background preview requests while the app is not in the foreground.
        window.__onRemoteLifecycle = function (foreground) {
            state.appForeground = foreground !== false;
            if (state.appForeground) state.appVisible = true;
            syncLiveBackground();
        };

        // Called by MainActivity when Android's back button is pressed while an
        // overlay (touchpad, sheets, or the library browser) is open.
        window.__remoteCloseOverlay = function () {
            if (state.touchpad.open) exitTouchpad();
            else if (state.settingsSheetOpen) closeSettingsSheet();
            else if (state.playerSheetOpen) closePlayerSheet();
            else if (state.sheetOpen) closeSheet();
            else if (state.libraryOpen) handleLibraryBack();
        };
    }

    function bindLibraryUi() {
        if (el.openLibraryBtn) el.openLibraryBtn.addEventListener('click', openLibraryView);
        if (el.libraryBackBtn) el.libraryBackBtn.addEventListener('click', handleLibraryBack);
        if (el.libraryRefreshBtn) {
            el.libraryRefreshBtn.addEventListener('click', function () {
                if (!state.library) return;
                if (state.emby && state.emby.status() === 'active') {
                    invalidateArtworkCaches();
                    state.library.forceRefresh();
                    showToast('Refreshing library…', 'info', 900);
                } else if (state.emby) {
                    state.emby.retryRestore().then(function () {
                        if (state.emby.status() === 'active') state.library.onSessionChanged();
                        renderLibrary();
                    });
                }
            });
        }
        if (el.libraryPlayerBtn) el.libraryPlayerBtn.addEventListener('click', openPlayerSheet);
        if (el.librarySizeControl) {
            el.librarySizeControl.addEventListener('click', function (event) {
                var button = event.target && event.target.closest ? event.target.closest('[data-size]') : null;
                if (!button || !state.library) return;
                var size = state.library.setSize(button.getAttribute('data-size'));
                try { window.localStorage.setItem('mediaRemote.library.size', size); } catch (e) { /* ignore */ }
                renderLibrary();
            });
        }
        if (el.librarySortControl) {
            el.librarySortControl.addEventListener('click', function (event) {
                var button = event.target && event.target.closest ? event.target.closest('[data-sort]') : null;
                if (!button || !state.library) return;
                var mode = button.getAttribute('data-sort') === 'shuffle' ? 'shuffle' : 'name';
                if (state.library.getSortMode && state.library.getSortMode() === mode) return;
                state.library.setSortMode(mode).then(function () {
                    if (el.libraryGrid) el.libraryGrid.scrollTop = 0;
                    renderLibrary();
                });
            });
        }
        if (el.libraryShuffleBtn) {
            el.libraryShuffleBtn.addEventListener('click', function () {
                if (!state.library) return;
                var snap = state.library.getState();
                if (snap.loading || snap.loadingMore) return;
                var promise = state.library.shuffleAgain();
                if (promise && typeof promise.then === 'function') {
                    promise.then(function (changed) {
                        if (!changed) return;
                        if (el.libraryGrid) el.libraryGrid.scrollTop = 0;
                        renderLibrary();
                    });
                }
            });
        }
        if (el.librarySignOutBtn) {
            el.librarySignOutBtn.addEventListener('click', function () {
                if (!state.emby) return;
                state.emby.signOut().then(function () {
                    renderLibrary();
                    showToast('Signed out of Emby library', 'info', 1400);
                });
            });
        }
        if (el.libraryStatePrimaryBtn) {
            el.libraryStatePrimaryBtn.addEventListener('click', function () {
                if (state.libraryStateAction === 'retry-session') {
                    if (!state.emby) return;
                    state.emby.retry().then(function () { renderLibrary(); });
                } else {
                    openConnectionWizard({ step: state.config.embyServerUrl ? 3 : 1 });
                    showToast('Sign in with your Emby account to restore library access.', 'info', 2400);
                }
            });
        }
        if (el.libraryStateRetryBtn) {
            el.libraryStateRetryBtn.addEventListener('click', function () {
                if (state.library) state.library.retry().then(function () { renderLibrary(); });
            });
        }
        if (el.libraryLoadMoreBtn) {
            el.libraryLoadMoreBtn.addEventListener('click', function () {
                if (state.library) state.library.loadMore();
            });
        }
        if (el.libraryGrid) {
            el.libraryGrid.addEventListener('click', function (event) {
                var tile = event.target && event.target.closest ? event.target.closest('.media-tile') : null;
                if (!tile || !state.library) return;
                var id = tile.getAttribute('data-item-id');
                var snap = state.library.getState();
                var item = null;
                for (var i = 0; i < snap.items.length; i++) {
                    if (snap.items[i].id === id) { item = snap.items[i]; break; }
                }
                if (!item) return;
                state.library.openItem(item).then(function (result) {
                    if (result && result.action === 'play') playLibraryItem(result.item, result.queueItemIds);
                    else if (result && result.action === 'navigate') {
                        if (el.libraryGrid) el.libraryGrid.scrollTop = 0;
                        renderLibrary();
                    }
                });
            });
            el.libraryGrid.addEventListener('scroll', function () {
                if (!state.library || !state.libraryOpen) return;
                var snap = state.library.getState();
                if (snap.view !== 'browse' || !snap.hasMore || snap.loading || snap.loadingMore) return;
                if (el.libraryGrid.scrollTop + el.libraryGrid.clientHeight >= el.libraryGrid.scrollHeight - 140) {
                    state.library.loadMore();
                }
            }, { passive: true });
        }
        if (el.closePlayerSheetBtn) el.closePlayerSheetBtn.addEventListener('click', closePlayerSheet);
        if (el.playerBackdrop) {
            el.playerBackdrop.addEventListener('click', function (event) {
                if (event.target === el.playerBackdrop) closePlayerSheet();
            });
        }
        if (el.playerSaveBtn) el.playerSaveBtn.addEventListener('click', savePlayerConfiguration);
        if (el.playerRefreshBtn) {
            el.playerRefreshBtn.addEventListener('click', function () {
                requestPlayerConfiguration(true).then(function () {
                    if (state.playerConfig) showPlayerStatus('info', 'Player detection refreshed.');
                });
            });
        }
        window.addEventListener('resize', scheduleLibraryLayout);
        window.addEventListener('orientationchange', scheduleLibraryLayout);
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
        el.connectionSheet = document.getElementById('connectionSheet');
        el.closeSheetBtn = document.getElementById('closeSheetBtn');
        el.connectForm = document.getElementById('connectForm');
        el.usernameInput = document.getElementById('usernameInput');
        el.passwordInput = document.getElementById('passwordInput');
        el.testResult = document.getElementById('testResult');
        el.connectBtn = document.getElementById('connectBtn');
        el.disconnectBtn = document.getElementById('disconnectBtn');
        el.receiverMeta = document.getElementById('receiverMeta');
        el.connEyebrow = document.getElementById('connEyebrow');
        el.sheetTitle = document.getElementById('sheetTitle');
        el.connStep1 = document.getElementById('connStep1');
        el.connStep2 = document.getElementById('connStep2');
        el.connStep3 = document.getElementById('connStep3');
        el.embyDiscoveryStatus = document.getElementById('embyDiscoveryStatus');
        el.embyServerList = document.getElementById('embyServerList');
        el.connStep1Error = document.getElementById('connStep1Error');
        el.connStep1PrevBtn = document.getElementById('connStep1PrevBtn');
        el.connSkipBtn = document.getElementById('connSkipBtn');
        el.manualServerInput = document.getElementById('manualServerInput');
        el.manualServerError = document.getElementById('manualServerError');
        el.connStep2PrevBtn = document.getElementById('connStep2PrevBtn');
        el.manualConnectBtn = document.getElementById('manualConnectBtn');
        el.connServerName = document.getElementById('connServerName');
        el.connServerUrl = document.getElementById('connServerUrl');
        el.connStep3PrevBtn = document.getElementById('connStep3PrevBtn');
        el.appShell = document.querySelector('.app-shell');
        el.liveBackground = document.getElementById('liveBackground');
        el.liveBgFrameA = document.getElementById('liveBgFrameA');
        el.liveBgFrameB = document.getElementById('liveBgFrameB');
        el.settingsBackdrop = document.getElementById('settingsBackdrop');
        el.settingsSheet = document.getElementById('settingsSheet');
        el.closeSettingsBtn = document.getElementById('closeSettingsBtn');
        el.openConnectionSettingsBtn = document.getElementById('openConnectionSettingsBtn');
        el.liveVideoEnabledToggle = document.getElementById('liveVideoEnabledToggle');
        el.glassOpacitySlider = document.getElementById('glassOpacitySlider');
        el.glassOpacityValue = document.getElementById('glassOpacityValue');
        el.liveBgStatus = document.getElementById('liveBgStatus');
        el.refreshEmbyLibraryBtn = document.getElementById('refreshEmbyLibraryBtn');
        el.embyRefreshPanel = document.getElementById('embyRefreshPanel');
        el.embyRefreshStatusText = document.getElementById('embyRefreshStatusText');
        el.embyRefreshPercent = document.getElementById('embyRefreshPercent');
        el.embyRefreshProgressTrack = document.getElementById('embyRefreshProgressTrack');
        el.embyRefreshProgressBar = document.getElementById('embyRefreshProgressBar');
        el.embyRefreshElapsed = document.getElementById('embyRefreshElapsed');
        el.embyRefreshEta = document.getElementById('embyRefreshEta');
        el.embyRefreshStages = document.getElementById('embyRefreshStages');
        el.embyRefreshStageScanning = document.getElementById('embyRefreshStageScanning');
        el.embyRefreshStageMetadata = document.getElementById('embyRefreshStageMetadata');
        el.embyRefreshStageArtwork = document.getElementById('embyRefreshStageArtwork');
        el.embyRefreshStageSynchronizing = document.getElementById('embyRefreshStageSynchronizing');
        el.embyRefreshMessage = document.getElementById('embyRefreshMessage');
        el.playerSettingsBtn = document.getElementById('playerSettingsBtn');
        el.openLibraryBtn = document.getElementById('openLibraryBtn');
        el.libraryView = document.getElementById('libraryView');
        el.libraryBackBtn = document.getElementById('libraryBackBtn');
        el.libraryRefreshBtn = document.getElementById('libraryRefreshBtn');
        el.libraryPlayerBtn = document.getElementById('libraryPlayerBtn');
        el.librarySessionBar = document.getElementById('librarySessionBar');
        el.librarySessionText = document.getElementById('librarySessionText');
        el.librarySignOutBtn = document.getElementById('librarySignOutBtn');
        el.libraryToolbar = document.getElementById('libraryToolbar');
        el.libraryChips = document.getElementById('libraryChips');
        el.librarySizeControl = document.getElementById('librarySizeControl');
        el.librarySortControl = document.getElementById('librarySortControl');
        el.libraryShuffleBtn = document.getElementById('libraryShuffleBtn');
        el.libraryCrumbs = document.getElementById('libraryCrumbs');
        el.libraryLibraries = document.getElementById('libraryLibraries');
        el.libraryEyebrow = document.getElementById('libraryEyebrow');
        el.libraryTitle = document.getElementById('libraryTitle');
        el.libraryState = document.getElementById('libraryState');
        el.libraryStateSpinner = document.getElementById('libraryStateSpinner');
        el.libraryStateIcon = document.getElementById('libraryStateIcon');
        el.libraryStateTitle = document.getElementById('libraryStateTitle');
        el.libraryStateMessage = document.getElementById('libraryStateMessage');
        el.libraryStatePrimaryBtn = document.getElementById('libraryStatePrimaryBtn');
        el.libraryStateRetryBtn = document.getElementById('libraryStateRetryBtn');
        el.libraryGridWrap = document.getElementById('libraryGridWrap');
        el.libraryGrid = document.getElementById('libraryGrid');
        el.libraryFooter = document.getElementById('libraryFooter');
        el.libraryFooterText = document.getElementById('libraryFooterText');
        el.libraryLoadMoreBtn = document.getElementById('libraryLoadMoreBtn');
        el.playerBackdrop = document.getElementById('playerBackdrop');
        el.playerSheet = document.getElementById('playerSheet');
        el.closePlayerSheetBtn = document.getElementById('closePlayerSheetBtn');
        el.playerSheetStatus = document.getElementById('playerSheetStatus');
        el.playerSheetBody = document.getElementById('playerSheetBody');
        el.playerSaveBtn = document.getElementById('playerSaveBtn');
        el.playerRefreshBtn = document.getElementById('playerRefreshBtn');
    }

    function init() {
        cacheElements();
        bindButtons();
        bindUi();
        initializeLiveBackground();
        state.initRestorePromise = initializeLibrary();
        initializeEmbyLibraryRefresh();
        updateUI();
        updateTouchpadStatus();

        requestReceiverDiscovery();
        if (state.config.host && state.config.authMode === 'token' && state.config.token) {
            connect();
        } else if (state.config.host && state.config.authMode === 'pin') {
            connect();
        } else if (state.config.embyServerUrl) {
            // A securely stored Emby session can be restored without asking for
            // credentials even when the PC receiver is not currently linked.
            var restorePromise = state.initRestorePromise || Promise.resolve(null);
            restorePromise.then(function (snapshot) {
                var snap = snapshot || (state.emby ? state.emby.getSnapshot() : null);
                if (snap && snap.status === 'active') {
                    state.directEmbySignedIn = true;
                    state.authError = 'Emby signed in · PC remote unavailable — tap to reconnect';
                    updateUI();
                    renderLibrary();
                } else if (!state.sheetOpen && !state.formConnecting) {
                    openConnectionWizard({ step: 3 });
                }
            });
        } else {
            openConnectionWizard({ step: 1 });
        }
    }

    if (document.readyState === 'loading') {
        document.addEventListener('DOMContentLoaded', init);
    } else {
        init();
    }
})();
