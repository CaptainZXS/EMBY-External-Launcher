package com.mediaremote.app

import android.annotation.SuppressLint
import android.app.Activity
import android.content.Intent
import android.content.pm.ApplicationInfo
import android.content.res.AssetManager
import android.graphics.Color
import android.net.Uri
import android.os.Build
import android.os.Bundle
import android.util.Base64
import android.util.Log
import android.util.LruCache
import android.view.View
import android.view.ViewGroup
import android.webkit.JavascriptInterface
import android.webkit.RenderProcessGoneDetail
import android.webkit.WebChromeClient
import android.webkit.WebResourceRequest
import android.webkit.WebResourceResponse
import android.webkit.WebSettings
import android.webkit.WebView
import android.webkit.WebViewClient
import org.json.JSONArray
import org.json.JSONObject
import java.io.ByteArrayInputStream
import java.io.ByteArrayOutputStream
import java.io.InputStream
import java.net.DatagramPacket
import java.net.DatagramSocket
import java.net.HttpURLConnection
import java.net.Inet4Address
import java.net.InetAddress
import java.net.NetworkInterface
import java.net.SocketTimeoutException
import java.net.URL
import java.net.URLEncoder
import java.util.Collections
import java.util.concurrent.Executors
import java.util.zip.GZIPInputStream

/**
 * Single-activity Android WebView shell.
 *
 * The remote-control and library UI lives in app/src/main/assets/www and is
 * served to the WebView through a virtual http://appassets.local origin. The
 * native layer hosts the WebView, handles the Android back button, performs
 * LAN discovery, and provides the secure Emby session bridge (keystore-encrypted
 * token storage, authenticated API requests and authenticated artwork proxy).
 */
class MainActivity : Activity() {

    private lateinit var webView: WebView
    private lateinit var embyStore: EmbySessionStore
    private lateinit var embyAuthClient: EmbyAuthClient
    private val authJobs = java.util.concurrent.ConcurrentHashMap<String, EmbyAuthJob>()

    @Volatile
    private var embySession: EmbySession? = null

    private fun deviceDisplayName(): String {
        val maker = Build.MANUFACTURER?.trim().orEmpty()
        val model = Build.MODEL?.trim().orEmpty()
        return when {
            model.isEmpty() -> "Android device"
            maker.isEmpty() || model.startsWith(maker, ignoreCase = true) -> model
            else -> "$maker $model"
        }
    }

    @Volatile
    private var overlayOpen: Boolean = false

    private val embyImageCache = object : LruCache<String, CachedImage>(IMAGE_CACHE_BYTES) {
        override fun sizeOf(key: String, value: CachedImage): Int = value.bytes.size
    }

    private val imageFetchLocks = java.util.concurrent.ConcurrentHashMap<String, Any>()
    private val imageExecutor = Executors.newFixedThreadPool(4)

    private fun clearArtworkCache() {
        embyImageCache.evictAll()
        imageFetchLocks.clear()
    }

    private data class CachedImage(val bytes: ByteArray, val mime: String)

    /** Session state is @Volatile; fall back to the secure store if it is not loaded yet. */
    private fun currentEmbySession(): EmbySession? {
        embySession?.let { return it }
        return try {
            val stored = embyStore.load()
            if (stored != null) embySession = stored
            stored
        } catch (_: Exception) {
            null
        }
    }

    private fun sanitizeImageItemId(raw: String?): String {
        val itemId = raw?.trim().orEmpty()
        if (itemId.isEmpty() || itemId.length > 128 || itemId.contains("..")) return ""
        if (!itemId.all { it.code in 33..126 && it != '/' && it != '\\' && it != '?' && it != '#' && it != '%' }) {
            return ""
        }
        return itemId
    }

    private fun sanitizeImageType(raw: String?): String {
        return IMAGE_TYPES.firstOrNull { it.equals(raw?.trim(), ignoreCase = true) } ?: "Primary"
    }

    private fun sanitizeImageTag(raw: String?): String {
        return (raw ?: "").trim().take(200).filter { it.code in 32..126 }
    }

    private inner class BackBridge {
        @JavascriptInterface
        fun setOverlayOpen(open: Boolean) {
            overlayOpen = open
        }

        /**
         * LAN discovery for the in-process Emby External Launcher remote server.
         * Broadcasts the supported probe over UDP 8765 and asynchronously returns
         * discovered PCs through window.__onRemoteDiscovery(jsonString).
         */
        @JavascriptInterface
        fun discover() {
            Thread {
                val results = discoverRemoteServers()
                val array = JSONArray()
                for (item in results) array.put(item)
                val callbackPayload = JSONObject.quote(array.toString())
                runOnUiThread {
                    webView.evaluateJavascript(
                        "window.__onRemoteDiscovery && window.__onRemoteDiscovery($callbackPayload);",
                        null
                    )
                }
            }.start()
        }

        /**
         * Emby LAN server discovery: broadcasts the documented UDP 7359 probe
         * "who is EmbyServer?" and returns discovered servers through
         * window.__onEmbyServerDiscovery(jsonString).
         */
        @JavascriptInterface
        fun discoverEmbyServers() {
            Thread {
                val servers = discoverEmbyServerList()
                val array = JSONArray()
                for (item in servers) array.put(item)
                val callbackPayload = JSONObject.quote(array.toString())
                runOnUiThread {
                    webView.evaluateJavascript(
                        "window.__onEmbyServerDiscovery && window.__onEmbyServerDiscovery($callbackPayload);",
                        null
                    )
                }
            }.start()
        }

        /**
         * Validate an Emby server address with the real public API endpoint
         * GET /System/Info/Public before account login. Result is delivered to
         * window.__onEmbyProbe({id, ok, status, error?, server?}).
         */
        @JavascriptInterface
        fun probeEmbyServer(url: String, callbackId: String) {
            Thread {
                val result = probeEmbyServerInternal(url)
                val payload = JSONObject()
                    .put("id", callbackId)
                    .put("ok", result.ok)
                    .put("status", result.status)
                    .put("error", result.error)
                if (result.server != null) payload.put("server", result.server)
                val quoted = JSONObject.quote(payload.toString())
                runOnUiThread {
                    webView.evaluateJavascript(
                        "window.__onEmbyProbe && window.__onEmbyProbe($quoted);",
                        null
                    )
                }
            }.start()
        }

        /**
         * Native Android Emby login (discovery/probe result -> native HTTP
         * authentication against the selected server -> Keystore session).
         * Result is delivered to window.__onEmbyAuthResult(jsonString) and the
         * access token never enters JavaScript.
         */
        @JavascriptInterface
        fun authenticateEmby(serverUrl: String, username: String, password: String, callbackId: String) {
            val id = callbackId.trim().take(80)
            if (id.isEmpty() || authJobs.containsKey(id)) return
            val job = EmbyAuthJob(id)
            authJobs[id] = job
            val safeServerUrl = serverUrl.take(400)
            val safeUsername = username.take(200)
            val safePassword = password.take(400)
            Thread {
                val outcome = embyAuthClient.authenticate(safeServerUrl, safeUsername, safePassword, job)
                val payload = JSONObject()
                    .put("id", id)
                    .put("ok", outcome.ok)
                    .put("status", outcome.status)
                    .put("code", outcome.code)
                    .put("message", outcome.message)
                outcome.server?.let { payload.put("server", it) }
                if (outcome.ok && outcome.session != null && !job.cancelled.get()) {
                    val saved = saveEmbySessionInternal(
                        outcome.session.serverUrl,
                        outcome.session.accessToken,
                        outcome.session.userId,
                        outcome.session.userName,
                        outcome.session.serverId
                    )
                    val savedObj = try { JSONObject(saved) } catch (_: Exception) {
                        JSONObject().put("hasSession", false)
                    }
                    payload.put("session", savedObj)
                }
                authJobs.remove(id)
                if (job.cancelled.get()) {
                    payload.put("ok", false).put("code", "CANCELLED")
                        .put("message", "Sign-in was cancelled.")
                }
                val quoted = JSONObject.quote(payload.toString())
                runOnUiThread {
                    if (!isFinishing && !isDestroyed) {
                        webView.evaluateJavascript(
                            "window.__onEmbyAuthResult && window.__onEmbyAuthResult($quoted);",
                            null
                        )
                    }
                }
            }.start()
        }

        @JavascriptInterface
        fun cancelEmbyAuth(callbackId: String) {
            authJobs[callbackId.trim().take(80)]?.cancel()
        }

        /**
         * Launch the premium in-app Media3/ExoPlayer video player for a
         * playable Emby item. The native player loads the secure Emby session
         * from the Keystore store and streams directly from Emby.
         */
        @JavascriptInterface
        fun openPlayer(itemId: String, queueItemIdsJson: String, title: String) {
            val id = itemId.trim()
            if (id.isEmpty() || id.length > 128 ||
                !id.all { it.isLetterOrDigit() || it == '-' || it == '_' }
            ) return
            val queue = queueItemIdsJson.take(16 * 1024)
            val safeTitle = title.take(200)
            runOnUiThread {
                try {
                    val intent = Intent(this@MainActivity, PlayerActivity::class.java)
                        .putExtra(PlayerActivity.EXTRA_ITEM_ID, id)
                        .putExtra(PlayerActivity.EXTRA_QUEUE_IDS, queue)
                        .putExtra(PlayerActivity.EXTRA_TITLE, safeTitle)
                    startActivity(intent)
                } catch (_: Exception) { }
            }
        }

        @JavascriptInterface
        fun getDeviceName(): String = deviceDisplayName()

        /** Persist the Emby session securely. Returns non-secret session info JSON. */
        @JavascriptInterface
        fun saveEmbySession(
            serverUrl: String,
            accessToken: String,
            userId: String,
            userName: String,
            serverId: String
        ): String = saveEmbySessionInternal(serverUrl, accessToken, userId, userName, serverId)

        @JavascriptInterface
        fun clearEmbySession() {
            embySession = null
            try { embyStore.clear() } catch (_: Exception) { }
            clearArtworkCache()
        }

        /** Clear the native authenticated artwork LRU after a server library refresh. */
        @JavascriptInterface
        fun clearEmbyImageCache() {
            clearArtworkCache()
        }

        /**
         * Native artwork fallback for WebView environments where intercepted
         * image responses are unavailable. Returns a real server image as a
         * data: URL through window.__onEmbyImageResult; the access token never
         * leaves the native side.
         */
        @JavascriptInterface
        fun getEmbyImage(
            itemId: String,
            type: String,
            tag: String,
            index: Int,
            maxWidth: Int,
            callbackId: String
        ) {
            val id = callbackId.trim().take(80)
            if (id.isEmpty()) return
            val safeItemId = sanitizeImageItemId(itemId)
            val safeType = sanitizeImageType(type)
            val safeTag = sanitizeImageTag(tag)
            val safeIndex = index.coerceIn(0, 50)
            val safeWidth = maxWidth.coerceIn(64, 1600)
            try {
                imageExecutor.execute {
                    val outcome = if (safeItemId.isEmpty()) {
                        ImageFetchOutcome(404)
                    } else {
                        val session = currentEmbySession()
                        if (session == null) ImageFetchOutcome(401)
                        else fetchEmbyImage(session, safeItemId, safeType, safeIndex, safeTag, safeWidth)
                    }
                    val payload = JSONObject()
                        .put("id", id)
                        .put("ok", outcome.ok)
                        .put("status", outcome.status)
                    val image = outcome.image
                    if (outcome.ok && image != null) {
                        payload.put("mime", image.mime)
                        payload.put(
                            "dataUrl",
                            "data:" + image.mime + ";base64," +
                                Base64.encodeToString(image.bytes, Base64.NO_WRAP)
                        )
                    }
                    val quoted = JSONObject.quote(payload.toString())
                    runOnUiThread {
                        if (!isFinishing && !isDestroyed) {
                            webView.evaluateJavascript(
                                "window.__onEmbyImageResult && window.__onEmbyImageResult($quoted);",
                                null
                            )
                        }
                    }
                }
            } catch (_: Exception) { }
        }

        /** Non-secret session info only; the access token is never returned to JS. */
        @JavascriptInterface
        fun getEmbySessionInfo(): String = embySessionInfoJson()

        /**
         * Perform an authenticated Emby REST request natively. path must be a
         * same-server absolute API path such as /Users/{id}/Views. The result is
         * delivered to window.__onEmbyResponse({id,status,body,error}).
         */
        @JavascriptInterface
        fun embyRequest(method: String, path: String, body: String, callbackId: String) {
            Thread {
                val result = performEmbyRequest(method, path, body)
                val payload = JSONObject()
                    .put("id", callbackId)
                    .put("status", result.first)
                    .put("body", result.second)
                    .put("error", result.third)
                val quoted = JSONObject.quote(payload.toString())
                runOnUiThread {
                    webView.evaluateJavascript(
                        "window.__onEmbyResponse && window.__onEmbyResponse($quoted);",
                        null
                    )
                }
            }.start()
        }

        /** Open the official PotPlayer website in the device browser. */
        @JavascriptInterface
        fun openExternalUrl(url: String) {
            try {
                val uri = Uri.parse(url)
                val host = uri.host?.lowercase() ?: return
                if (uri.scheme == "https" && (host == "potplayer.tv" || host == "www.potplayer.tv")) {
                    val intent = Intent(Intent.ACTION_VIEW, uri)
                        .addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
                    startActivity(intent)
                }
            } catch (_: Exception) { }
        }
    }

    private fun saveEmbySessionInternal(
        serverUrl: String,
        accessToken: String,
        userId: String,
        userName: String,
        serverId: String
    ): String {
        val normalized = serverUrl.trim().trimEnd('/')
        if (!(normalized.startsWith("http://") || normalized.startsWith("https://")) ||
            accessToken.isBlank() || userId.isBlank()
        ) {
            return JSONObject()
                .put("hasSession", false)
                .put("saved", false)
                .put("error", "invalid_session")
                .toString()
        }
        val session = EmbySession(
            serverUrl = normalized,
            accessToken = accessToken.trim(),
            userId = userId.trim(),
            userName = userName.trim(),
            serverId = serverId.trim()
        )
        embySession = session
        val saved = try { embyStore.save(session) } catch (_: Exception) { false }
        clearArtworkCache()
        return session.infoJson().put("saved", saved).toString()
    }

    private fun embySessionInfoJson(): String {
        val session = embySession ?: return JSONObject().put("hasSession", false).toString()
        return session.infoJson().put("saved", true).toString()
    }

    private fun performEmbyRequest(method: String, path: String, body: String): Triple<Int, String, String> {
        val session = currentEmbySession() ?: return Triple(401, "", "NO_SESSION")
        val upper = method.uppercase()
        if (upper != "GET" && upper != "POST") return Triple(400, "", "BAD_METHOD")
        if (!path.startsWith("/") || path.startsWith("//") || path.contains("..") ||
            path.contains("://") || path.contains("\\") || path.contains('\n') || path.contains('\r')
        ) {
            return Triple(400, "", "BAD_PATH")
        }
        var connection: HttpURLConnection? = null
        return try {
            val url = URL(session.serverUrl.trimEnd('/') + path)
            if (url.protocol != "http" && url.protocol != "https") return Triple(400, "", "BAD_URL")
            connection = (url.openConnection() as HttpURLConnection).apply {
                requestMethod = upper
                connectTimeout = 15_000
                readTimeout = 20_000
                instanceFollowRedirects = false
                setRequestProperty("X-Emby-Token", session.accessToken)
                setRequestProperty("Accept", "application/json")
                if (upper == "POST") {
                    doOutput = true
                    setRequestProperty("Content-Type", "application/json; charset=utf-8")
                    val bytes = (if (body.isBlank()) "{}" else body).toByteArray(Charsets.UTF_8)
                    setFixedLengthStreamingMode(bytes.size)
                    outputStream.use { it.write(bytes) }
                }
            }
            val status = connection.responseCode
            val stream = if (status in 200..299) connection.inputStream else connection.errorStream
            val text = stream?.use { input ->
                val bytes = readLimited(input, MAX_JSON_RESPONSE_BYTES) ?: ByteArray(0)
                String(bytes, Charsets.UTF_8)
            } ?: ""
            Triple(status, text, "")
        } catch (_: SocketTimeoutException) {
            Triple(0, "", "TIMEOUT")
        } catch (_: java.net.ConnectException) {
            Triple(0, "", "CONNECT_ERROR")
        } catch (_: java.net.UnknownHostException) {
            Triple(0, "", "DNS_ERROR")
        } catch (_: javax.net.ssl.SSLException) {
            Triple(0, "", "TLS_ERROR")
        } catch (e: Exception) {
            if (e.message.orEmpty().contains("cleartext", ignoreCase = true)) {
                Triple(0, "", "CLEARTEXT_BLOCKED")
            } else {
                Triple(0, "", "NETWORK_ERROR")
            }
        } finally {
            try { connection?.disconnect() } catch (_: Exception) { }
        }
    }

    private data class EmbyProbeResult(val ok: Boolean, val server: JSONObject?, val status: Int, val error: String)

    private fun discoverEmbyServerList(): List<JSONObject> {
        val results = mutableListOf<JSONObject>()
        val port = 7359
        val probe = "who is EmbyServer?".toByteArray(Charsets.UTF_8)
        val targets = mutableSetOf<InetAddress>()
        try { targets.add(InetAddress.getByName("255.255.255.255")) } catch (_: Exception) { }
        val isEmulator = Build.FINGERPRINT.contains("generic", ignoreCase = true) ||
            Build.MODEL.contains("sdk", ignoreCase = true) ||
            Build.PRODUCT.contains("sdk", ignoreCase = true)
        if (isEmulator) {
            try { targets.add(InetAddress.getByName("10.0.2.2")) } catch (_: Exception) { }
        }
        try {
            for (iface in Collections.list(NetworkInterface.getNetworkInterfaces())) {
                if (!iface.isUp || iface.isLoopback) continue
                for (address in iface.interfaceAddresses) {
                    if (address.address !is Inet4Address) continue
                    val broadcast = address.broadcast ?: continue
                    if (broadcast is Inet4Address) targets.add(broadcast)
                }
            }
        } catch (_: Exception) { }

        val buffer = ByteArray(8192)
        val seen = mutableSetOf<String>()
        val socket = DatagramSocket()
        try {
            socket.broadcast = true
            socket.soTimeout = 250
            repeat(2) {
                for (target in targets) {
                    try {
                        socket.send(DatagramPacket(probe, probe.size, target, port))
                    } catch (_: Exception) { }
                }
                Thread.sleep(70)
            }
            val deadline = System.currentTimeMillis() + 1800
            while (System.currentTimeMillis() < deadline) {
                val packet = DatagramPacket(buffer, buffer.size)
                try {
                    socket.receive(packet)
                } catch (_: SocketTimeoutException) {
                    continue
                } catch (_: Exception) {
                    break
                }
                val text = String(packet.data, packet.offset, packet.length, Charsets.UTF_8)
                val obj = try { JSONObject(text) } catch (_: Exception) { continue }
                val name = firstNonEmpty(obj, "Name", "name")
                val id = firstNonEmpty(obj, "Id", "id")
                val reported = firstNonEmpty(obj, "Address", "address")
                val source = packet.address?.hostAddress ?: continue
                if (name.isEmpty() && id.isEmpty()) continue
                val url = buildEmbyEndpointUrl(reported, source)
                val dedupe = id.ifEmpty { url }
                if (!seen.add(dedupe)) continue
                val portValue = try {
                    val parsed = URL(url)
                    if (parsed.port > 0) parsed.port else if (parsed.protocol == "https") 443 else 80
                } catch (_: Exception) { 8096 }
                val item = JSONObject()
                    .put("id", dedupe)
                    .put("name", name.ifEmpty { source })
                    .put("url", url)
                    .put("host", source)
                    .put("port", portValue)
                    .put("address", reported)
                results.add(item)
            }
        } catch (_: Exception) {
            // Discovery is best effort; manual connection remains available.
        } finally {
            try { socket.close() } catch (_: Exception) { }
        }
        return results
    }

    private fun firstNonEmpty(obj: JSONObject, vararg keys: String): String {
        for (key in keys) {
            try {
                val value = obj.optString(key, "")
                if (value.isNotEmpty()) return value
            } catch (_: Exception) { }
        }
        return ""
    }

    private fun buildEmbyEndpointUrl(reportedAddress: String, sourceIp: String): String {
        if (reportedAddress.isBlank()) return "http://$sourceIp:8096"
        var value = reportedAddress.trim()
        var scheme = "http"
        if (value.startsWith("https://", ignoreCase = true)) {
            scheme = "https"
            value = value.substring(8)
        } else if (value.startsWith("http://", ignoreCase = true)) {
            value = value.substring(7)
        }
        val slash = value.indexOf('/')
        if (slash >= 0) value = value.substring(0, slash)
        var port = if (scheme == "https") 8920 else 8096
        val lastColon = value.lastIndexOf(':')
        if (lastColon > 0 && lastColon < value.length - 1) {
            val parsedPort = value.substring(lastColon + 1).toIntOrNull()
            if (parsedPort != null && parsedPort in 1..65535) {
                port = parsedPort
                if (parsedPort == 443 || parsedPort == 8920) scheme = "https"
            }
        }
        return "$scheme://$sourceIp:$port"
    }

    private fun normalizeEmbyServerUrl(raw: String): String? {
        var text = raw.trim()
        if (text.isEmpty() || text.length > 320) return null
        if (!text.startsWith("http://", ignoreCase = true) && !text.startsWith("https://", ignoreCase = true)) {
            text = "http://$text"
        }
        return try {
            val uri = Uri.parse(text)
            val scheme = uri.scheme?.lowercase() ?: return null
            if (scheme != "http" && scheme != "https") return null
            val host = uri.host ?: return null
            if (host.isBlank()) return null
            val port = if (uri.port > 0) ":${uri.port}" else ""
            val path = (uri.path ?: "").trimEnd('/')
            "$scheme://$host$port$path"
        } catch (_: Exception) {
            null
        }
    }

    private fun probeEmbyServerInternal(rawUrl: String): EmbyProbeResult {
        val outcome = embyAuthClient.preflight(rawUrl, EmbyAuthJob("probe"))
        return EmbyProbeResult(outcome.ok, outcome.server, outcome.status, outcome.code)
    }

    private fun discoverRemoteServers(): List<JSONObject> {
        val results = mutableListOf<JSONObject>()
        val port = 8765
        val probe = "who is EmbyLauncherRemote?".toByteArray(Charsets.UTF_8)
        val targets = mutableSetOf<InetAddress>()
        try { targets.add(InetAddress.getByName("255.255.255.255")) } catch (_: Exception) { }

        // The emulator route to the host machine is a real address, not a simulated server.
        val isEmulator = Build.FINGERPRINT.contains("generic", ignoreCase = true) ||
            Build.MODEL.contains("sdk", ignoreCase = true) ||
            Build.PRODUCT.contains("sdk", ignoreCase = true)
        if (isEmulator) {
            try { targets.add(InetAddress.getByName("10.0.2.2")) } catch (_: Exception) { }
        }

        try {
            for (iface in Collections.list(NetworkInterface.getNetworkInterfaces())) {
                if (!iface.isUp || iface.isLoopback) continue
                for (address in iface.interfaceAddresses) {
                    if (address.address !is Inet4Address) continue
                    val broadcast = address.broadcast ?: continue
                    if (broadcast is Inet4Address) targets.add(broadcast)
                }
            }
        } catch (_: Exception) { }

        val buffer = ByteArray(4096)
        val seen = mutableSetOf<String>()
        val socket = DatagramSocket()
        try {
            socket.broadcast = true
            socket.soTimeout = 300
            repeat(2) {
                for (target in targets) {
                    try {
                        socket.send(DatagramPacket(probe, probe.size, target, port))
                    } catch (_: Exception) { }
                }
                Thread.sleep(80)
            }
            val deadline = System.currentTimeMillis() + 1700
            while (System.currentTimeMillis() < deadline) {
                val packet = DatagramPacket(buffer, buffer.size)
                try {
                    socket.receive(packet)
                } catch (_: SocketTimeoutException) {
                    continue
                } catch (_: Exception) {
                    break
                }
                val text = String(packet.data, packet.offset, packet.length, Charsets.UTF_8)
                val obj = try { JSONObject(text) } catch (_: Exception) { continue }
                if (obj.optString("service") != "emby-launcher-remote") continue
                val host = packet.address?.hostAddress ?: continue
                val serverPort = obj.optInt("port", port)
                val id = obj.optString("id", "$host:$serverPort")
                if (!seen.add(id)) continue
                val item = JSONObject()
                item.put("id", id)
                item.put("name", obj.optString("name", host))
                item.put("host", host)
                item.put("port", serverPort)
                item.put("version", obj.optString("version", ""))
                item.put("url", "http://$host:$serverPort")
                results.add(item)
            }
        } catch (_: Exception) {
            // Discovery is best effort; the UI still offers manual fallback.
        } finally {
            try { socket.close() } catch (_: Exception) { }
        }
        return results
    }

    @SuppressLint("SetJavaScriptEnabled")
    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)

        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.LOLLIPOP) {
            window.statusBarColor = Color.parseColor("#070A0F")
            window.navigationBarColor = Color.parseColor("#070A0F")
        }

        embyStore = EmbySessionStore(applicationContext)
        embySession = embyStore.load()
        embyAuthClient = EmbyAuthClient(applicationContext, deviceDisplayName())

        webView = WebView(this).apply {
            layoutParams = ViewGroup.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT,
                ViewGroup.LayoutParams.MATCH_PARENT
            )
            setBackgroundColor(Color.parseColor("#070A0F"))
            overScrollMode = View.OVER_SCROLL_NEVER
            isVerticalScrollBarEnabled = false
            isHorizontalScrollBarEnabled = false
            settings.apply {
                javaScriptEnabled = true
                domStorageEnabled = true
                javaScriptCanOpenWindowsAutomatically = false
                setSupportMultipleWindows(false)
                allowFileAccess = false
                allowContentAccess = false
                builtInZoomControls = false
                displayZoomControls = false
                setSupportZoom(false)
                useWideViewPort = true
                loadWithOverviewMode = false
                mediaPlaybackRequiresUserGesture = true
                mixedContentMode = WebSettings.MIXED_CONTENT_NEVER_ALLOW
                cacheMode = WebSettings.LOAD_DEFAULT
                if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O) {
                    safeBrowsingEnabled = false
                }
            }
            // The remote UI is local, intentionally self-contained and never navigates away.
            webChromeClient = WebChromeClient()
            webViewClient = object : WebViewClient() {
                override fun shouldInterceptRequest(
                    view: WebView,
                    request: WebResourceRequest
                ): WebResourceResponse? {
                    val uri = Uri.parse(request.url?.toString() ?: return null)
                    if (uri.host != VIRTUAL_HOST) return null
                    val path = uri.path ?: "/"
                    if (path == "/emby-image") return proxyEmbyImage(uri)
                    return serveAsset(path)
                }

                override fun shouldOverrideUrlLoading(
                    view: WebView,
                    request: WebResourceRequest
                ): Boolean {
                    val url = request.url?.toString() ?: return true
                    return !url.startsWith("http://$VIRTUAL_HOST/")
                }

                override fun onRenderProcessGone(
                    view: WebView?,
                    detail: RenderProcessGoneDetail?
                ): Boolean {
                    // Recover cleanly if Android kills the WebView renderer for memory.
                    view?.destroy()
                    recreate()
                    return true
                }
            }
            addJavascriptInterface(BackBridge(), "AndroidRemote")
        }

        setContentView(webView)

        val debuggable = (applicationInfo.flags and ApplicationInfo.FLAG_DEBUGGABLE) != 0
        if (debuggable) {
            WebView.setWebContentsDebuggingEnabled(true)
        }

        webView.loadUrl("http://$VIRTUAL_HOST/index.html")
    }

    /**
     * Authenticated Emby artwork proxy. JS [img] tags point at
     * http://appassets.local/emby-image?itemId=...&type=...&tag=...&maxWidth=...
     * so the access token never appears in URLs or DOM. Supports primary
     * artwork, episode thumbs, backdrops (with index) and parent/fallback item
     * IDs, validates real image bytes, follows same-host redirects while
     * preserving the token, retries transient network/5xx failures once and
     * deduplicates concurrent requests for the same cache key.
     */
    private fun proxyEmbyImage(uri: Uri): WebResourceResponse {
        val itemId = sanitizeImageItemId(uri.getQueryParameter("itemId"))
        if (itemId.isEmpty()) return imageError(404)
        val type = sanitizeImageType(uri.getQueryParameter("type"))
        val index = (uri.getQueryParameter("index")?.toIntOrNull() ?: 0).coerceIn(0, 50)
        val tag = sanitizeImageTag(uri.getQueryParameter("tag"))
        val maxWidth = (uri.getQueryParameter("maxWidth")?.toIntOrNull() ?: 320).coerceIn(64, 1600)
        val session = currentEmbySession() ?: return imageError(401)
        val outcome = fetchEmbyImage(session, itemId, type, index, tag, maxWidth)
        if (!outcome.ok || outcome.image == null) {
            Log.w(TAG, "Artwork proxy failed item=$itemId type=$type status=${outcome.status}")
            return imageError(outcome.status)
        }
        return imageResponse(outcome.image, 200)
    }

    private data class ImageFetchOutcome(val status: Int, val image: CachedImage? = null) {
        val ok: Boolean get() = status == 200 && image != null
    }

    /** Shared cache + in-flight dedupe used by both the WebView proxy and JS bridge. */
    private fun fetchEmbyImage(
        session: EmbySession,
        itemId: String,
        type: String,
        index: Int,
        tag: String,
        maxWidth: Int
    ): ImageFetchOutcome {
        val cacheKey = "${session.serverUrl}|$itemId|$type|$index|$tag|$maxWidth"
        embyImageCache.get(cacheKey)?.let { cached -> return ImageFetchOutcome(200, cached) }
        val lock = imageFetchLocks.computeIfAbsent(cacheKey) { Any() }
        synchronized(lock) {
            embyImageCache.get(cacheKey)?.let { cached -> return ImageFetchOutcome(200, cached) }
            val outcome = downloadEmbyImage(session, itemId, type, index, tag, maxWidth)
            if (outcome.ok && outcome.image != null) {
                embyImageCache.put(cacheKey, outcome.image)
            }
            return outcome
        }
    }

    private fun buildEmbyImageUrl(
        session: EmbySession,
        itemId: String,
        type: String,
        index: Int,
        tag: String,
        maxWidth: Int
    ): URL {
        val base = session.serverUrl.trimEnd('/')
        val encodedItem = URLEncoder.encode(itemId, "UTF-8").replace("+", "%20")
        val path = if (type.equals("Backdrop", ignoreCase = true)) {
            "$base/Items/$encodedItem/Images/${Uri.encode(type)}/$index"
        } else if (index > 0) {
            "$base/Items/$encodedItem/Images/${Uri.encode(type)}/$index"
        } else {
            "$base/Items/$encodedItem/Images/${Uri.encode(type)}"
        }
        val query = StringBuilder("?maxWidth=").append(maxWidth).append("&quality=90")
        if (tag.isNotEmpty()) {
            query.append("&tag=").append(URLEncoder.encode(tag, "UTF-8"))
        }
        return URL(path + query.toString())
    }

    private fun downloadEmbyImage(
        session: EmbySession,
        itemId: String,
        type: String,
        index: Int,
        tag: String,
        maxWidth: Int
    ): ImageFetchOutcome {
        var url = buildEmbyImageUrl(session, itemId, type, index, tag, maxWidth)
        var lastStatus = 502
        for (attempt in 0 until 2) {
            var redirects = 0
            while (redirects <= 3) {
                var connection: HttpURLConnection? = null
                try {
                    connection = (url.openConnection() as HttpURLConnection).apply {
                        requestMethod = "GET"
                        connectTimeout = 10_000
                        readTimeout = 15_000
                        instanceFollowRedirects = false
                        useCaches = false
                        defaultUseCaches = false
                        setRequestProperty("X-Emby-Token", session.accessToken)
                        setRequestProperty("Accept", "image/*,*/*;q=0.8")
                        setRequestProperty("Accept-Encoding", "identity")
                        setRequestProperty("Cache-Control", "no-cache")
                        setRequestProperty("Connection", "close")
                    }
                    val status = connection.responseCode
                    if (status in 300..399 && redirects < 3) {
                        val location = connection.getHeaderField("Location")
                        if (location.isNullOrBlank()) {
                            lastStatus = 502
                            break
                        }
                        val next = URL(url, location)
                        // Preserve the auth token only for the same host; never
                        // downgrade an HTTPS image URL to cleartext HTTP.
                        if (!next.host.equals(url.host, ignoreCase = true) ||
                            (url.protocol.equals("https", ignoreCase = true) &&
                                !next.protocol.equals("https", ignoreCase = true))
                        ) {
                            return ImageFetchOutcome(502)
                        }
                        url = next
                        redirects++
                        try { connection.disconnect() } catch (_: Exception) { }
                        connection = null
                        continue
                    }
                    if (status !in 200..299) {
                        lastStatus = if (status in 400..599) status else 502
                        if (status >= 500 || status == 429) break
                        return ImageFetchOutcome(lastStatus)
                    }
                    val contentEncoding = connection.contentEncoding?.lowercase().orEmpty()
                    val headerMime = connection.contentType?.substringBefore(';')?.trim()?.lowercase()
                    val bytes = if (contentEncoding.contains("gzip")) {
                        GZIPInputStream(connection.inputStream).use { readLimited(it, MAX_IMAGE_BYTES) }
                    } else {
                        connection.inputStream.use { readLimited(it, MAX_IMAGE_BYTES) }
                    }
                    if (bytes == null || bytes.isEmpty()) {
                        lastStatus = 502
                        break
                    }
                    val mime = sniffImageMime(bytes)
                        ?: headerMime?.takeIf { it.startsWith("image/") }
                    if (mime == null) {
                        // A 200 HTML/JSON/error page must never be cached as artwork.
                        lastStatus = 502
                        return ImageFetchOutcome(lastStatus)
                    }
                    return ImageFetchOutcome(200, CachedImage(bytes, mime))
                } catch (_: SocketTimeoutException) {
                    lastStatus = 504
                    break
                } catch (_: javax.net.ssl.SSLException) {
                    lastStatus = 502
                    return ImageFetchOutcome(lastStatus)
                } catch (_: Exception) {
                    lastStatus = 502
                    break
                } finally {
                    try { connection?.disconnect() } catch (_: Exception) { }
                }
            }
            if (attempt == 0 && (lastStatus >= 500 || lastStatus == 429)) {
                try { Thread.sleep(120) } catch (_: InterruptedException) { Thread.currentThread().interrupt() }
                continue
            }
            break
        }
        return ImageFetchOutcome(lastStatus)
    }

    private fun sniffImageMime(bytes: ByteArray): String? {
        fun byteAt(i: Int): Int = bytes[i].toInt() and 0xFF
        if (bytes.size >= 3 && byteAt(0) == 0xFF && byteAt(1) == 0xD8 && byteAt(2) == 0xFF) {
            return "image/jpeg"
        }
        if (bytes.size >= 8 && byteAt(0) == 0x89 && byteAt(1) == 0x50 && byteAt(2) == 0x4E &&
            byteAt(3) == 0x47 && byteAt(4) == 0x0D && byteAt(5) == 0x0A && byteAt(6) == 0x1A &&
            byteAt(7) == 0x0A
        ) return "image/png"
        if (bytes.size >= 6 && byteAt(0) == 0x47 && byteAt(1) == 0x49 && byteAt(2) == 0x46 &&
            byteAt(3) == 0x38 && (byteAt(4) == 0x37 || byteAt(4) == 0x39) && byteAt(5) == 0x61
        ) return "image/gif"
        if (bytes.size >= 12 && byteAt(0) == 0x52 && byteAt(1) == 0x49 && byteAt(2) == 0x46 &&
            byteAt(3) == 0x46 && byteAt(8) == 0x57 && byteAt(9) == 0x45 && byteAt(10) == 0x42 &&
            byteAt(11) == 0x50
        ) return "image/webp"
        if (bytes.size >= 2 && byteAt(0) == 0x42 && byteAt(1) == 0x4D) return "image/bmp"
        return null
    }

    private fun imageResponse(image: CachedImage, status: Int): WebResourceResponse {
        val headers = if (status == 200) {
            mapOf(
                "Cache-Control" to "no-cache, no-store, must-revalidate",
                "Pragma" to "no-cache",
                "Expires" to "0",
                "Content-Length" to image.bytes.size.toString(),
                "X-Content-Type-Options" to "nosniff"
            )
        } else noStoreHeaders()
        return WebResourceResponse(
            image.mime, null, status, if (status == 200) "OK" else "Unavailable",
            headers, ByteArrayInputStream(image.bytes)
        )
    }

    private fun imageError(status: Int): WebResourceResponse {
        val safeStatus = if (status in 400..599) status else 404
        return WebResourceResponse(
            "image/jpeg", null, safeStatus, "Unavailable",
            noStoreHeaders(), ByteArrayInputStream(ByteArray(0))
        )
    }

    private fun readLimited(input: InputStream, limit: Int): ByteArray? {
        val out = ByteArrayOutputStream()
        val buffer = ByteArray(8192)
        var total = 0
        while (true) {
            val read = input.read(buffer)
            if (read < 0) break
            total += read
            if (total > limit) return null
            out.write(buffer, 0, read)
        }
        return out.toByteArray()
    }

    private fun serveAsset(path: String): WebResourceResponse {
        val relative = when {
            path.isEmpty() || path == "/" -> "index.html"
            else -> path.removePrefix("/")
        }

        if (relative.contains("..") || relative.startsWith("/")) {
            return notFound()
        }

        val assetPath = "www/$relative"
        val mime = when (relative.substringAfterLast('.', "").lowercase()) {
            "html" -> "text/html"
            "css" -> "text/css"
            "js" -> "application/javascript"
            "svg" -> "image/svg+xml"
            "png" -> "image/png"
            "webp" -> "image/webp"
            "ico" -> "image/x-icon"
            "json" -> "application/json"
            else -> "application/octet-stream"
        }
        val encoding = if (mime.startsWith("text/") || mime == "application/javascript" ||
            mime == "application/json" || mime == "image/svg+xml"
        ) "utf-8" else null

        return try {
            val stream = assets.open(assetPath, AssetManager.ACCESS_STREAMING)
            WebResourceResponse(mime, encoding, 200, "OK", noStoreHeaders(), stream)
        } catch (e: Exception) {
            notFound()
        }
    }

    private fun notFound(): WebResourceResponse {
        return WebResourceResponse(
            "text/plain",
            "utf-8",
            404,
            "Not Found",
            noStoreHeaders(),
            ByteArrayInputStream(ByteArray(0))
        )
    }

    private fun noStoreHeaders(): Map<String, String> = mapOf(
        "Cache-Control" to "no-store",
        "X-Content-Type-Options" to "nosniff"
    )

    override fun onResume() {
        super.onResume()
        webView.onResume()
        notifyRemoteLifecycle(true)
    }

    override fun onPause() {
        notifyRemoteLifecycle(false)
        webView.onPause()
        super.onPause()
    }

    private fun notifyRemoteLifecycle(foreground: Boolean) {
        try {
            webView.evaluateJavascript(
                "window.__onRemoteLifecycle && window.__onRemoteLifecycle($foreground);",
                null
            )
        } catch (_: Exception) { }
    }

    @Deprecated("Deprecated in Android API 33; still used for API 24-32 and app back handling")
    @Suppress("DEPRECATION")
    override fun onBackPressed() {
        if (overlayOpen) {
            webView.evaluateJavascript(
                "window.__remoteCloseOverlay && window.__remoteCloseOverlay();",
                null
            )
        } else {
            super.onBackPressed()
        }
    }

    override fun onDestroy() {
        for (job in authJobs.values) {
            try { job.cancel() } catch (_: Exception) { }
        }
        authJobs.clear()
        try { imageExecutor.shutdownNow() } catch (_: Exception) { }
        webView.removeJavascriptInterface("AndroidRemote")
        webView.loadUrl("about:blank")
        webView.destroy()
        super.onDestroy()
    }

    private companion object {
        const val VIRTUAL_HOST = "appassets.local"
        const val TAG = "EmbyArtwork"
        const val IMAGE_CACHE_BYTES = 24 * 1024 * 1024
        const val MAX_IMAGE_BYTES = 8 * 1024 * 1024
        const val MAX_JSON_RESPONSE_BYTES = 4 * 1024 * 1024
        val IMAGE_TYPES = listOf("Primary", "Backdrop", "Thumb", "Logo", "Banner", "Art", "Disc")
    }
}
