package com.mediaremote.app

import android.content.Context
import android.net.Uri
import org.json.JSONObject
import java.io.ByteArrayOutputStream
import java.io.InputStream
import java.net.ConnectException
import java.net.HttpURLConnection
import java.net.SocketTimeoutException
import java.net.URL
import java.net.URLEncoder
import java.net.UnknownHostException
import java.util.UUID
import java.util.concurrent.atomic.AtomicBoolean
import javax.net.ssl.SSLException

/** Cancellation handle for an in-flight native Emby auth request. */
class EmbyAuthJob(val id: String) {
    val cancelled = AtomicBoolean(false)

    @Volatile
    var connection: HttpURLConnection? = null

    fun cancel() {
        cancelled.set(true)
        try { connection?.disconnect() } catch (_: Exception) { }
    }
}

data class EmbyHttpResult(
    val status: Int = 0,
    val body: String = "",
    val code: String = "",
    val message: String = ""
)

data class EmbyProbeOutcome(
    val ok: Boolean,
    val server: JSONObject?,
    val status: Int,
    val code: String,
    val message: String
)

data class EmbyLoginOutcome(
    val ok: Boolean,
    val status: Int,
    val code: String,
    val message: String,
    val server: JSONObject? = null,
    val session: EmbySession? = null
)

/**
 * Native Android Emby authentication client used by the Media Remote app.
 *
 * Flow (same architecture as the launcher's desktop EmbyApiClient, but executed
 * directly by the Android app so the selected LAN Emby server can be reached
 * without routing credentials through another timeout chain):
 *  1. Normalize and validate the selected server URL.
 *  2. Probe GET /System/Info/Public to prove reachability and that the target
 *     really is an Emby Server before any password is transmitted.
 *  3. POST /Users/AuthenticateByName with Emby's required JSON body and
 *     X-Emby-Authorization client/device headers.
 *  4. Validate the returned access token with GET /Users/{userId}.
 *  5. Return the session for Android Keystore storage (token never enters JS).
 *
 * Every request is cancellable through [EmbyAuthJob]; transport failures,
 * timeouts, TLS failures, invalid credentials and server-side HTTP errors are
 * classified into distinct error codes instead of being collapsed into a
 * generic network timeout.
 */
class EmbyAuthClient(context: Context, private val deviceName: String) {
    private val prefs = context.applicationContext.getSharedPreferences(PREFS_NAME, Context.MODE_PRIVATE)
    val deviceId: String
        get() {
            val existing = prefs.getString(KEY_DEVICE_ID, null)
            if (!existing.isNullOrBlank()) return existing
            val generated = "E2EL-ANDROID-" + UUID.randomUUID().toString().replace("-", "").take(16)
            prefs.edit().putString(KEY_DEVICE_ID, generated).apply()
            return generated
        }

    fun preflight(rawUrl: String, job: EmbyAuthJob): EmbyProbeOutcome {
        val baseUrl = normalizeServerUrl(rawUrl)
            ?: return EmbyProbeOutcome(false, null, 0, "INVALID_SERVER", invalidServerMessage())
        val result = execute(job, "GET", "$baseUrl/System/Info/Public", emptyMap(), null)
        if (result.status == 0) {
            return EmbyProbeOutcome(false, null, 0, result.code.ifBlank { "EMBY_UNAVAILABLE" }, result.message)
        }
        if (result.status !in 200..299) {
            return EmbyProbeOutcome(false, null, result.status, httpStatusErrorCode(result.status),
                describeHttpError(result, "probe"))
        }
        val obj = try { JSONObject(result.body) } catch (_: Exception) { null }
            ?: return EmbyProbeOutcome(false, null, result.status, "NOT_EMBY",
                "That address responded but did not return Emby server information.")
        val id = obj.optString("Id").trim()
        val name = obj.optString("ServerName").ifBlank { obj.optString("Name") }.trim()
        if (id.isBlank() || name.isBlank()) {
            return EmbyProbeOutcome(false, null, result.status, "NOT_EMBY",
                "That address is not an Emby server.")
        }
        val server = JSONObject()
            .put("id", id)
            .put("name", name)
            .put("version", obj.optString("Version"))
            .put("url", baseUrl)
        return EmbyProbeOutcome(true, server, result.status, "", "")
    }

    fun authenticate(rawUrl: String, username: String, password: String, job: EmbyAuthJob): EmbyLoginOutcome {
        val user = username.trim()
        if (user.isEmpty() || password.isEmpty()) {
            return EmbyLoginOutcome(false, 0, "AUTH_FAILED", "Enter your Emby username and password.")
        }
        val baseUrl = normalizeServerUrl(rawUrl)
            ?: return EmbyLoginOutcome(false, 0, "INVALID_SERVER", invalidServerMessage())

        // 1. Reachability + Emby identification before sending credentials.
        val probe = preflight(baseUrl, job)
        if (!probe.ok || probe.server == null) {
            return EmbyLoginOutcome(false, probe.status, probe.code, probe.message)
        }

        // 2. Authenticate against the documented Emby endpoint.
        val safeDevice = escapeAuthValue(deviceName.ifBlank { "Android device" })
        val safeDeviceId = escapeAuthValue(deviceId)
        val authHeader = "Emby Client=\"Emby External Launcher\", Device=\"$safeDevice\", " +
            "DeviceId=\"$safeDeviceId\", Version=\"1.0.0\""
        val body = try {
            JSONObject().put("Username", user).put("Pw", password).toString()
        } catch (_: Exception) {
            return EmbyLoginOutcome(false, 0, "AUTH_FAILED", "Could not prepare the sign-in request.")
        }
        val login = execute(
            job,
            "POST",
            "$baseUrl/Users/AuthenticateByName",
            mapOf(
                "Content-Type" to "application/json; charset=utf-8",
                "Accept" to "application/json",
                "X-Emby-Authorization" to authHeader,
                "X-Emby-Client" to "Emby External Launcher",
                "X-Emby-Device-Name" to deviceName.ifBlank { "Android device" },
                "X-Emby-Device-Id" to deviceId,
                "X-Emby-Client-Version" to "1.0.0"
            ),
            body
        )
        if (login.status == 0) {
            return EmbyLoginOutcome(false, 0, login.code.ifBlank { "EMBY_UNAVAILABLE" }, login.message)
        }
        if (login.status == 401) {
            return EmbyLoginOutcome(false, 401, "AUTH_FAILED", "Invalid Emby username or password.")
        }
        if (login.status == 403) {
            return EmbyLoginOutcome(false, 403, "FORBIDDEN_USER",
                "This Emby account is not allowed to sign in on this server.")
        }
        if (login.status == 429) {
            return EmbyLoginOutcome(false, 429, "RATE_LIMITED",
                "Too many sign-in attempts. Wait a moment and try again.")
        }
        if (login.status !in 200..299) {
            return EmbyLoginOutcome(false, login.status, httpStatusErrorCode(login.status),
                describeHttpError(login, "sign-in"))
        }

        val payload = try { JSONObject(login.body) } catch (_: Exception) { null }
            ?: return EmbyLoginOutcome(false, login.status, "EMBY_SERVER_ERROR",
                "The Emby server returned an unreadable sign-in response.")
        val token = payload.optString("AccessToken").ifBlank { payload.optString("accessToken") }.trim()
        val userObj = payload.optJSONObject("User")
        val userId = (userObj?.optString("Id") ?: "").trim()
        val userName = (userObj?.optString("Name") ?: "").trim().ifEmpty { user }
        val serverId = payload.optString("ServerId").trim()
            .ifEmpty { userObj?.optString("ServerId")?.trim().orEmpty() }
            .ifEmpty { probe.server.optString("id") }
        if (token.isEmpty() || userId.isEmpty()) {
            return EmbyLoginOutcome(false, login.status, "EMBY_SERVER_ERROR",
                "The Emby server did not return a valid user session.")
        }

        // 3. Validate the returned token before persisting it in the Keystore.
        val check = execute(
            job,
            "GET",
            "$baseUrl/Users/${URLEncoder.encode(userId, "UTF-8")}",
            mapOf("X-Emby-Token" to token, "Accept" to "application/json"),
            null
        )
        if (check.status == 0) {
            return EmbyLoginOutcome(false, 0, check.code.ifBlank { "EMBY_UNAVAILABLE" }, check.message)
        }
        if (check.status == 401) {
            return EmbyLoginOutcome(false, 401, "EMBY_SERVER_ERROR",
                "The Emby server rejected the new session token. Try signing in again.")
        }
        if (check.status !in 200..299) {
            return EmbyLoginOutcome(false, check.status, httpStatusErrorCode(check.status),
                describeHttpError(check, "session validation"))
        }
        val verifiedUser = try { JSONObject(check.body) } catch (_: Exception) { null }
        val verifiedId = verifiedUser?.optString("Id")?.trim().orEmpty()
        if (verifiedId.isNotEmpty() && !verifiedId.equals(userId, ignoreCase = true)) {
            return EmbyLoginOutcome(false, check.status, "EMBY_SERVER_ERROR",
                "The Emby server returned a different user for the new session.")
        }

        val session = EmbySession(
            serverUrl = baseUrl,
            accessToken = token,
            userId = userId,
            userName = userName,
            serverId = serverId
        )
        return EmbyLoginOutcome(true, 200, "", "Authenticated", probe.server, session)
    }

    private fun execute(
        job: EmbyAuthJob,
        method: String,
        urlString: String,
        headers: Map<String, String>,
        body: String?
    ): EmbyHttpResult {
        if (job.cancelled.get()) return cancelledResult()
        var connection: HttpURLConnection? = null
        var currentUrl = urlString
        try {
            for (redirect in 0..2) {
                if (job.cancelled.get()) return cancelledResult()
                val url = URL(currentUrl)
                if (url.protocol != "http" && url.protocol != "https") {
                    return EmbyHttpResult(0, "", "INVALID_SERVER", invalidServerMessage())
                }
                val conn = (url.openConnection() as HttpURLConnection).apply {
                    requestMethod = method
                    connectTimeout = CONNECT_TIMEOUT_MS
                    readTimeout = READ_TIMEOUT_MS
                    instanceFollowRedirects = false
                    useCaches = false
                    defaultUseCaches = false
                    setRequestProperty("Accept", "application/json")
                    setRequestProperty("Accept-Encoding", "identity")
                    setRequestProperty("Connection", "close")
                    setRequestProperty("Cache-Control", "no-cache")
                    setRequestProperty("User-Agent", "Emby External Launcher/1.0.0 (Android)")
                    for ((key, value) in headers) setRequestProperty(key, value)
                }
                connection = conn
                job.connection = conn
                if (job.cancelled.get()) {
                    try { conn.disconnect() } catch (_: Exception) { }
                    return cancelledResult()
                }
                if (method == "POST") {
                    conn.doOutput = true
                    if (!headers.keys.any { it.equals("Content-Type", ignoreCase = true) }) {
                        conn.setRequestProperty("Content-Type", "application/json; charset=utf-8")
                    }
                    val bytes = (body ?: "{}").toByteArray(Charsets.UTF_8)
                    conn.setFixedLengthStreamingMode(bytes.size)
                    conn.outputStream.use { it.write(bytes) }
                }
                val status = conn.responseCode
                if (status in 300..399) {
                    val location = conn.getHeaderField("Location")
                    try { conn.disconnect() } catch (_: Exception) { }
                    connection = null
                    job.connection = null
                    if (location.isNullOrBlank()) {
                        return EmbyHttpResult(status, "", "EMBY_SERVER_ERROR",
                            "The Emby server returned an unexpected redirect (HTTP $status).")
                    }
                    val next = URL(url, location)
                    // Never downgrade HTTPS to cleartext or redirect credentials to another host.
                    if (!next.host.equals(url.host, ignoreCase = true) ||
                        (url.protocol == "https" && next.protocol != "https")) {
                        return EmbyHttpResult(status, "", "EMBY_SERVER_ERROR",
                            "The Emby server redirected to an unexpected address.")
                    }
                    currentUrl = next.toString()
                    continue
                }
                val stream = if (status in 200..299) conn.inputStream else conn.errorStream
                val text = stream?.use { readLimited(it, MAX_RESPONSE_BYTES) } ?: ""
                return EmbyHttpResult(status, text)
            }
            return EmbyHttpResult(0, "", "EMBY_SERVER_ERROR", "Too many redirects from the Emby server.")
        } catch (_: SocketTimeoutException) {
            if (job.cancelled.get()) return cancelledResult()
            return EmbyHttpResult(0, "", "EMBY_TIMEOUT",
                "The Emby server did not respond in time. Check the server address and your network connection.")
        } catch (_: SSLException) {
            if (job.cancelled.get()) return cancelledResult()
            return EmbyHttpResult(0, "", "EMBY_TLS_ERROR",
                "The secure HTTPS connection to the Emby server failed. Check the certificate and server address.")
        } catch (_: UnknownHostException) {
            if (job.cancelled.get()) return cancelledResult()
            return EmbyHttpResult(0, "", "EMBY_UNAVAILABLE",
                "The Emby server hostname could not be resolved. Check the server address and network.")
        } catch (_: ConnectException) {
            if (job.cancelled.get()) return cancelledResult()
            return EmbyHttpResult(0, "", "EMBY_UNAVAILABLE",
                "Could not connect to the Emby server. Check that it is running and the address/port are correct.")
        } catch (e: Exception) {
            if (job.cancelled.get()) return cancelledResult()
            val text = e.message.orEmpty()
            if (text.contains("cleartext", ignoreCase = true)) {
                return EmbyHttpResult(0, "", "EMBY_CLEARTEXT_BLOCKED",
                    "Android blocked the unencrypted connection to this Emby server.")
            }
            return EmbyHttpResult(0, "", "EMBY_UNAVAILABLE",
                "Could not reach the Emby server. Check the server address and network connection.")
        } finally {
            job.connection = null
            try { connection?.disconnect() } catch (_: Exception) { }
        }
    }

    private fun cancelledResult() = EmbyHttpResult(0, "", "CANCELLED", "Sign-in was cancelled.")

    private fun readLimited(input: InputStream, limit: Int): String {
        val out = ByteArrayOutputStream()
        val buffer = ByteArray(8192)
        var total = 0
        while (true) {
            val read = input.read(buffer)
            if (read < 0) break
            total += read
            if (total > limit) break
            out.write(buffer, 0, read)
        }
        return String(out.toByteArray(), Charsets.UTF_8)
    }

    private fun describeHttpError(result: EmbyHttpResult, action: String): String {
        val serverMessage = try {
            val obj = JSONObject(result.body)
            obj.optString("Message").ifBlank { obj.optString("error").ifBlank { obj.optString("Error") } }
        } catch (_: Exception) { "" }
        if (result.status >= 500) {
            return if (serverMessage.isNotBlank()) "Emby server error (HTTP ${result.status}): $serverMessage"
            else "The Emby server reported a server error (HTTP ${result.status}) during $action."
        }
        return when (result.status) {
            404 -> "The Emby API was not found at this address (HTTP 404). Check the server address, port and base path."
            401, 403 -> "The Emby server refused the $action request (HTTP ${result.status})."
            else -> if (serverMessage.isNotBlank()) serverMessage
            else "The Emby server returned HTTP ${result.status} during $action."
        }
    }

    private fun httpStatusErrorCode(status: Int): String = when {
        status >= 500 -> "EMBY_SERVER_ERROR"
        status == 404 -> "NOT_EMBY"
        status == 401 || status == 403 -> "FORBIDDEN_USER"
        status == 429 -> "RATE_LIMITED"
        else -> "EMBY_SERVER_ERROR"
    }

    companion object {
        private const val PREFS_NAME = "media_remote_emby_client"
        private const val KEY_DEVICE_ID = "emby_device_id"
        private const val CONNECT_TIMEOUT_MS = 8_000
        private const val READ_TIMEOUT_MS = 12_000
        private const val MAX_RESPONSE_BYTES = 2 * 1024 * 1024

        fun normalizeServerUrl(raw: String): String? {
            var text = raw.trim()
            if (text.isEmpty() || text.length > 320) return null
            if (!text.startsWith("http://", ignoreCase = true) &&
                !text.startsWith("https://", ignoreCase = true)
            ) {
                text = "http://$text"
            }
            return try {
                val uri = Uri.parse(text)
                val scheme = uri.scheme?.lowercase() ?: return null
                if (scheme != "http" && scheme != "https") return null
                val host = uri.host ?: return null
                if (host.isBlank()) return null
                if (!uri.userInfo.isNullOrEmpty()) return null
                if (!uri.query.isNullOrEmpty() || !uri.fragment.isNullOrEmpty()) return null
                val port = if (uri.port > 0) ":${uri.port}" else ""
                val path = (uri.path ?: "").trimEnd('/')
                "$scheme://$host$port$path"
            } catch (_: Exception) {
                null
            }
        }

        fun escapeAuthValue(value: String): String =
            value.replace("\\", "\\\\").replace("\"", "\\\"")
                .replace("\r", " ").replace("\n", " ")

        fun invalidServerMessage(): String =
            "Enter a valid Emby server address, for example http://192.168.0.104:8096."
    }
}
