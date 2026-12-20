package com.mediaremote.app

import android.annotation.SuppressLint
import android.app.Activity
import android.content.pm.ApplicationInfo
import android.content.res.AssetManager
import android.graphics.Color
import android.net.Uri
import android.os.Build
import android.os.Bundle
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
import java.net.DatagramPacket
import java.net.DatagramSocket
import java.net.Inet4Address
import java.net.InetAddress
import java.net.NetworkInterface
import java.net.SocketTimeoutException
import java.util.Collections

/**
 * Single-activity Android WebView shell.
 *
 * The entire remote-control UI lives in app/src/main/assets/www and is served to the
 * WebView through a virtual http://appassets.local origin. That gives the page a normal
 * web origin, so its WebSocket connection to the Windows receiver on the LAN is not
 * blocked as a file:// or mixed-content request. No UI or commands live in native code;
 * native code only hosts the WebView and handles the Android back button while a sheet
 * is open.
 */
class MainActivity : Activity() {

    private lateinit var webView: WebView

    @Volatile
    private var overlayOpen: Boolean = false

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

        @JavascriptInterface
        fun getDeviceName(): String {
            val maker = Build.MANUFACTURER?.trim().orEmpty()
            val model = Build.MODEL?.trim().orEmpty()
            return when {
                model.isEmpty() -> "Android device"
                maker.isEmpty() || model.startsWith(maker, ignoreCase = true) -> model
                else -> "$maker $model"
            }
        }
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
                    return serveAsset(uri.path ?: "/")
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
    }

    override fun onPause() {
        webView.onPause()
        super.onPause()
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
        webView.removeJavascriptInterface("AndroidRemote")
        webView.loadUrl("about:blank")
        webView.destroy()
        super.onDestroy()
    }

    private companion object {
        const val VIRTUAL_HOST = "appassets.local"
    }
}
