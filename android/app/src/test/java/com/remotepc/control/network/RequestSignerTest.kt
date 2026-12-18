package com.remotepc.control.network

import org.junit.Assert.assertEquals
import org.junit.Test
import java.util.Base64

class RequestSignerTest {
    @Test
    fun signsCanonicalStatusRequestWithStableCrossPlatformVector() {
        val key = ByteArray(32) { it.toByte() }
        val request = RequestSigner.sign(
            deviceId = "device-01",
            method = "POST",
            pathAndQuery = "/v1/status",
            timestamp = 1_700_000_000,
            requestId = "0123456789abcdef0123456789abcdef",
            keyBase64 = Base64.getEncoder().encodeToString(key),
            body = ByteArray(0)
        )

        assertEquals(
            "E3B0C44298FC1C149AFBF4C8996FB92427AE41E4649B934CA495991B7852B855",
            request.bodySha256
        )
        assertEquals(
            "6E38A766D591C9BBB6DE42243D8F82F1BB4304CC3B99D499BC75690429E63CD5",
            request.signature
        )
    }

    @Test
    fun createsWakeOnLanPacketWithSixSyncBytesAndSixteenMacRepeats() {
        val packet = WakeOnLanSender.createMagicPacket("01:23:45:67:89:AB")
        val mac = byteArrayOf(0x01, 0x23, 0x45, 0x67, 0x89.toByte(), 0xAB.toByte())

        assertEquals(102, packet.size)
        assertEquals(6, packet.take(6).count { it == 0xFF.toByte() })
        repeat(16) { repetition ->
            assertEquals(
                mac.toList(),
                packet.slice(6 + repetition * 6 until 12 + repetition * 6)
            )
        }
    }
}
