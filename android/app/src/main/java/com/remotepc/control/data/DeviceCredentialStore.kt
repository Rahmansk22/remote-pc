package com.remotepc.control.data

import android.security.keystore.KeyGenParameterSpec
import android.security.keystore.KeyProperties
import android.util.Base64
import org.json.JSONArray
import org.json.JSONObject
import java.nio.charset.StandardCharsets
import java.security.KeyStore
import javax.crypto.AEADBadTagException
import javax.crypto.Cipher
import javax.crypto.KeyGenerator
import javax.crypto.SecretKey
import javax.crypto.spec.GCMParameterSpec

class DeviceCredentialStore(context: android.content.Context) {
    private val preferences = context.getSharedPreferences(PREFERENCES_NAME, android.content.Context.MODE_PRIVATE)

    fun load(): List<RemoteComputer> {
        val protectedValue = preferences.getString(ENCRYPTED_VALUE, null) ?: return emptyList()
        val packed = Base64.decode(protectedValue, Base64.NO_WRAP)
        require(packed.size > GCM_IV_BYTES) { "Saved device data is incomplete." }

        return try {
            val iv = packed.copyOfRange(0, GCM_IV_BYTES)
            val encrypted = packed.copyOfRange(GCM_IV_BYTES, packed.size)
            try {
                val cipher = Cipher.getInstance(TRANSFORMATION)
                cipher.init(Cipher.DECRYPT_MODE, getOrCreateKey(), GCMParameterSpec(GCM_TAG_BITS, iv))
                cipher.updateAAD(AUTHENTICATED_DATA)
                val plainText = try {
                    cipher.doFinal(encrypted)
                } catch (exception: AEADBadTagException) {
                    throw IllegalStateException("Saved device credentials could not be authenticated.", exception)
                }

                try {
                    val array = JSONArray(String(plainText, StandardCharsets.UTF_8))
                    (0 until array.length()).map { index ->
                        val value = array.getJSONObject(index)
                        RemoteComputer(
                            deviceId = value.getString("deviceId"),
                            computerName = value.getString("computerName"),
                            host = value.getString("host"),
                            port = value.getInt("port"),
                            certificateSha256 = value.getString("certificateSha256"),
                            keyBase64 = value.getString("keyBase64"),
                            addedAtMillis = value.getLong("addedAtMillis"),
                            macAddress = value.optString("macAddress").takeIf(String::isNotBlank),
                            broadcastAddress = value.optString("broadcastAddress").takeIf(String::isNotBlank),
                            displayName = value.optString("displayName").takeIf(String::isNotBlank)
                        )
                    }
                } finally {
                    plainText.fill(0)
                }
            } finally {
                iv.fill(0)
                encrypted.fill(0)
            }
        } finally {
            packed.fill(0)
        }
    }

    fun save(computers: List<RemoteComputer>) {
        val array = JSONArray()
        computers.forEach { computer ->
            array.put(
                JSONObject()
                    .put("deviceId", computer.deviceId)
                    .put("computerName", computer.computerName)
                    .put("host", computer.host)
                    .put("port", computer.port)
                    .put("certificateSha256", computer.certificateSha256)
                    .put("keyBase64", computer.keyBase64)
                    .put("addedAtMillis", computer.addedAtMillis)
                    .put("macAddress", computer.macAddress)
                    .put("broadcastAddress", computer.broadcastAddress)
                    .put("displayName", computer.displayName)
            )
        }

        val plainText = array.toString().toByteArray(StandardCharsets.UTF_8)
        val cipher = Cipher.getInstance(TRANSFORMATION)
        cipher.init(Cipher.ENCRYPT_MODE, getOrCreateKey())
        cipher.updateAAD(AUTHENTICATED_DATA)
        val encrypted = cipher.doFinal(plainText)
        val packed = cipher.iv + encrypted
        try {
            val saved = preferences.edit()
                .putString(ENCRYPTED_VALUE, Base64.encodeToString(packed, Base64.NO_WRAP))
                .commit()
            check(saved) { "Unable to persist paired computer credentials." }
        } finally {
            packed.fill(0)
            plainText.fill(0)
            encrypted.fill(0)
        }
    }

    private fun getOrCreateKey(): SecretKey {
        val keyStore = KeyStore.getInstance(ANDROID_KEY_STORE).apply { load(null) }
        val existing = keyStore.getKey(KEY_ALIAS, null) as? SecretKey
        if (existing != null) {
            return existing
        }

        val generator = KeyGenerator.getInstance(KeyProperties.KEY_ALGORITHM_AES, ANDROID_KEY_STORE)
        generator.init(
            KeyGenParameterSpec.Builder(
                KEY_ALIAS,
                KeyProperties.PURPOSE_ENCRYPT or KeyProperties.PURPOSE_DECRYPT
            )
                .setBlockModes(KeyProperties.BLOCK_MODE_GCM)
                .setEncryptionPaddings(KeyProperties.ENCRYPTION_PADDING_NONE)
                .setRandomizedEncryptionRequired(true)
                .build()
        )
        return generator.generateKey()
    }

    private companion object {
        const val PREFERENCES_NAME = "remote_pc_devices"
        const val ENCRYPTED_VALUE = "protected_device_list"
        const val KEY_ALIAS = "remote_pc_control_device_store_v1"
        const val ANDROID_KEY_STORE = "AndroidKeyStore"
        const val TRANSFORMATION = "AES/GCM/NoPadding"
        const val GCM_IV_BYTES = 12
        const val GCM_TAG_BITS = 128
        val AUTHENTICATED_DATA = "RemotePcControl.DeviceList.v1".toByteArray(StandardCharsets.UTF_8)
    }
}
