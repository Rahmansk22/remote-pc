package com.remotepc.control.network

import com.remotepc.control.data.RemoteComputer
import org.junit.Assert.assertEquals
import org.junit.Assert.assertSame
import org.junit.Test

class MdnsDiscoveryTest {
    private val computer = RemoteComputer(
        deviceId = "0123456789abcdef0123456789abcdef",
        computerName = "STUDY-PC",
        host = "192.168.1.20",
        port = 47821,
        certificateSha256 = "A".repeat(64),
        keyBase64 = "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=",
        addedAtMillis = 1L
    )

    @Test
    fun resolveSavedComputersRefreshesHostByCertificateFingerprint() {
        val discovered = listOf(
            DiscoveredAgent(
                serviceName = "study-pc-abcdef._remotepc._tcp.local",
                host = "192.168.1.44",
                port = 47821,
                computerName = "STUDY-PC",
                certificateSha256 = "a".repeat(64)
            )
        )

        val updated = MdnsDiscovery.resolveSavedComputers(listOf(computer), discovered)

        assertEquals("192.168.1.44", updated.single().host)
    }

    @Test
    fun resolveSavedComputersDoesNotSwitchToADifferentCertificate() {
        val discovered = listOf(
            DiscoveredAgent(
                serviceName = "study-pc-ffffff._remotepc._tcp.local",
                host = "192.168.1.99",
                port = 47821,
                computerName = "STUDY-PC",
                certificateSha256 = "B".repeat(64)
            )
        )

        val updated = MdnsDiscovery.resolveSavedComputers(listOf(computer), discovered)

        assertSame(computer, updated.single())
    }

    @Test
    fun resolveSavedComputersDoesNotUpdateWhenIdentityIsUnavailable() {
        val discovered = listOf(
            DiscoveredAgent(
                serviceName = "study-pc._remotepc._tcp.local",
                host = "192.168.1.45",
                port = 47821,
                computerName = null,
                certificateSha256 = null
            )
        )

        val updated = MdnsDiscovery.resolveSavedComputers(listOf(computer), discovered)

        assertEquals(computer, updated.single())
    }
}
