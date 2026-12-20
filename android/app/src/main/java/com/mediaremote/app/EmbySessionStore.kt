package com.mediaremote.app

import android.content.Context
import android.security.keystore.KeyGenParameterSpec
import android.security.keystore.KeyProperties
import android.util.Base64
import org.json.JSONObject
import java.security.KeyStore
import javax.crypto.Cipher
import javax.crypto.KeyGenerator
import javax.crypto.SecretKey
import javax.crypto.spec.GCMParameterSpec

/**
 * Emby session data held by the native bridge. The access token never leaves
 * the native side after it has been stored: it is encrypted with an
 * Android-keystore AES-GCM key and kept in private SharedPreferences. JS only
 * sees the non-secret session info (server URL, user id/name, server id).
 */
data class EmbySession(
    val serverUrl: String,
    val accessToken: String,
    val userId: String,
    val userName: String,
    val serverId: String
) {
    fun infoJson(): JSONObject = JSONObject()
        .put("hasSession", true)
        .put("serverUrl", serverUrl)
        .put("userId", userId)
        .put("userName", userName)
        .put("serverId", serverId)
}

class EmbySessionStore(context: Context) {
    private val prefs = context.applicationContext.getSharedPreferences(PREFS_NAME, Context.MODE_PRIVATE)

    fun load(): EmbySession? {
        return try {
            val blob = prefs.getString(KEY_BLOB, null) ?: return null
            val raw = Base64.decode(blob, Base64.NO_WRAP)
            if (raw.size <= IV_LENGTH) return null
            val iv = raw.copyOfRange(0, IV_LENGTH)
            val encrypted = raw.copyOfRange(IV_LENGTH, raw.size)
            val cipher = Cipher.getInstance(TRANSFORMATION)
            cipher.init(Cipher.DECRYPT_MODE, key(), GCMParameterSpec(128, iv))
            val json = String(cipher.doFinal(encrypted), Charsets.UTF_8)
            val obj = JSONObject(json)
            val serverUrl = obj.optString("serverUrl").trim().trimEnd('/')
            val token = obj.optString("accessToken")
            val userId = obj.optString("userId")
            if (serverUrl.isEmpty() || token.isEmpty() || userId.isEmpty()) return null
            EmbySession(
                serverUrl = serverUrl,
                accessToken = token,
                userId = userId,
                userName = obj.optString("userName"),
                serverId = obj.optString("serverId")
            )
        } catch (_: Exception) {
            try { clear() } catch (_: Exception) { }
            null
        }
    }

    fun save(session: EmbySession): Boolean {
        return try {
            val json = JSONObject()
                .put("serverUrl", session.serverUrl)
                .put("accessToken", session.accessToken)
                .put("userId", session.userId)
                .put("userName", session.userName)
                .put("serverId", session.serverId)
                .toString()
            val cipher = Cipher.getInstance(TRANSFORMATION)
            cipher.init(Cipher.ENCRYPT_MODE, key())
            val combined = cipher.iv + cipher.doFinal(json.toByteArray(Charsets.UTF_8))
            prefs.edit().putString(KEY_BLOB, Base64.encodeToString(combined, Base64.NO_WRAP)).commit()
        } catch (_: Exception) {
            false
        }
    }

    fun clear() {
        prefs.edit().remove(KEY_BLOB).commit()
    }

    private fun key(): SecretKey {
        val keyStore = KeyStore.getInstance(ANDROID_KEYSTORE).apply { load(null) }
        val existing = keyStore.getKey(KEY_ALIAS, null) as? SecretKey
        if (existing != null) return existing
        val generator = KeyGenerator.getInstance(KeyProperties.KEY_ALGORITHM_AES, ANDROID_KEYSTORE)
        generator.init(
            KeyGenParameterSpec.Builder(
                KEY_ALIAS,
                KeyProperties.PURPOSE_ENCRYPT or KeyProperties.PURPOSE_DECRYPT
            )
                .setBlockModes(KeyProperties.BLOCK_MODE_GCM)
                .setEncryptionPaddings(KeyProperties.ENCRYPTION_PADDING_NONE)
                .setKeySize(256)
                .build()
        )
        return generator.generateKey()
    }

    private companion object {
        const val PREFS_NAME = "media_remote_secure"
        const val KEY_BLOB = "emby_session_v1"
        const val KEY_ALIAS = "media_remote_emby_session_key"
        const val ANDROID_KEYSTORE = "AndroidKeyStore"
        const val TRANSFORMATION = "AES/GCM/NoPadding"
        const val IV_LENGTH = 12
    }
}
