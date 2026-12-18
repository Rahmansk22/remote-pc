package com.remotepc.control.network

import java.nio.charset.StandardCharsets
import java.security.MessageDigest
import java.util.Base64
import java.util.Locale
import javax.crypto.Mac
import javax.crypto.spec.SecretKeySpec

data class RequestSignature(
    val deviceId: String,
    val timestamp: Long,
    val requestId: String,
    val bodySha256: String,
    val signature: String
)

object RequestSigner {
    fun sign(
        deviceId: String,
        method: String,
        pathAndQuery: String,
        timestamp: Long,
        requestId: String,
        keyBase64: String,
        body: ByteArray
    ): RequestSignature {
        require(deviceId.isNotBlank())
        require(method.isNotBlank())
        require(pathAndQuery.startsWith("/"))
        require(requestId.matches(Regex("[0-9a-fA-F]{32}")))

        val key = Base64.getDecoder().decode(keyBase64)
        require(key.size == 32) { "Saved device credential is invalid." }
        try {
            val bodyHash = MessageDigest.getInstance("SHA-256")
                .digest(body)
                .toHexString()
            val canonical = "${method.uppercase(Locale.ROOT)}\n$pathAndQuery\n$timestamp\n$requestId\n$bodyHash"
            val mac = Mac.getInstance("HmacSHA256")
            mac.init(SecretKeySpec(key, "HmacSHA256"))
            return RequestSignature(
                deviceId = deviceId,
                timestamp = timestamp,
                requestId = requestId,
                bodySha256 = bodyHash,
                signature = mac.doFinal(canonical.toByteArray(StandardCharsets.UTF_8)).toHexString()
            )
        } finally {
            key.fill(0)
        }
    }

    private fun ByteArray.toHexString(): String =
        joinToString(separator = "") { byte -> "%02X".format(byte.toInt() and 0xFF) }
}
