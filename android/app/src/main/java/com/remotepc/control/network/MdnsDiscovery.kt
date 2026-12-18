package com.remotepc.control.network

import android.content.Context
import android.net.nsd.NsdManager
import android.net.nsd.NsdServiceInfo
import com.remotepc.control.data.RemoteComputer
import java.nio.charset.StandardCharsets
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit

data class DiscoveredAgent(
    val serviceName: String,
    val host: String,
    val port: Int,
    val computerName: String?,
    val certificateSha256: String?
)

/**
 * Resolves nearby Windows agents advertised over multicast DNS. Results are
 * only used to refresh the saved private address of an already paired
 * computer; the agent certificate pin and request signature still decide
 * whether the connection is trusted.
 */
class MdnsDiscovery(context: Context) {
    private val nsdManager =
        context.applicationContext.getSystemService(Context.NSD_SERVICE) as NsdManager

    fun discover(timeoutMillis: Long = DEFAULT_TIMEOUT_MILLIS): List<DiscoveredAgent> {
        val results = ConcurrentHashMap<String, DiscoveredAgent>()
        val finished = CountDownLatch(1)
        val listener = object : NsdManager.DiscoveryListener {
            override fun onDiscoveryStarted(serviceType: String) = Unit

            override fun onStartDiscoveryFailed(serviceType: String, errorCode: Int) {
                finished.countDown()
            }

            override fun onStopDiscoveryFailed(serviceType: String, errorCode: Int) {
                finished.countDown()
            }

            override fun onDiscoveryStopped(serviceType: String) {
                finished.countDown()
            }

            override fun onServiceLost(serviceInfo: NsdServiceInfo) = Unit

            override fun onServiceFound(serviceInfo: NsdServiceInfo) {
                if (!serviceInfo.serviceType.isNullOrBlank() &&
                    !serviceInfo.serviceType.startsWith(SERVICE_TYPE.trimEnd('.'), ignoreCase = true)
                ) {
                    return
                }
                try {
                    nsdManager.resolveService(serviceInfo, object : NsdManager.ResolveListener {
                        override fun onResolveFailed(serviceInfo: NsdServiceInfo, errorCode: Int) = Unit

                        override fun onServiceResolved(resolved: NsdServiceInfo) {
                            val host = resolved.host?.hostAddress ?: return
                            if (!isPrivateIpv4(host) || resolved.port !in 1..65535) {
                                return
                            }

                            val attributes = resolved.attributes ?: emptyMap()
                            val certificate = attributes["cert"]
                                ?.let { String(it, StandardCharsets.UTF_8) }
                                ?.takeIf { it.matches(Regex("[0-9A-Fa-f]{64}")) }
                            val computerName = attributes["name"]
                                ?.let { String(it, StandardCharsets.UTF_8) }
                                ?.takeIf(String::isNotBlank)
                            val agent = DiscoveredAgent(
                                serviceName = resolved.serviceName ?: "",
                                host = host,
                                port = resolved.port,
                                computerName = computerName,
                                certificateSha256 = certificate
                            )
                            results["$host:${resolved.port}"] = agent
                        }
                    })
                } catch (_: IllegalArgumentException) {
                    // The service disappeared or is already being resolved.
                }
            }
        }

        try {
            nsdManager.discoverServices(SERVICE_TYPE, NsdManager.PROTOCOL_DNS_SD, listener)
        } catch (_: IllegalArgumentException) {
            return emptyList()
        }

        try {
            finished.await(timeoutMillis, TimeUnit.MILLISECONDS)
        } catch (_: InterruptedException) {
            Thread.currentThread().interrupt()
        } finally {
            try {
                nsdManager.stopServiceDiscovery(listener)
            } catch (_: IllegalArgumentException) {
                // Discovery already stopped.
            }
        }

        return results.values.toList()
    }

    companion object {
        private const val SERVICE_TYPE = "_remotepc._tcp."
        private const val DEFAULT_TIMEOUT_MILLIS = 3_000L

        fun resolveSavedComputers(
            computers: List<RemoteComputer>,
            discovered: List<DiscoveredAgent>
        ): List<RemoteComputer> {
            if (discovered.isEmpty() || computers.isEmpty()) {
                return computers
            }

            var changed = false
            val updated = computers.map { computer ->
                val match = discovered.firstOrNull {
                    it.port == computer.port &&
                        it.certificateSha256.equals(computer.certificateSha256, ignoreCase = true)
                } ?: discovered.firstOrNull {
                    it.port == computer.port &&
                        it.certificateSha256 == null &&
                        !it.computerName.isNullOrBlank() &&
                        it.computerName.equals(computer.computerName, ignoreCase = true)
                }

                if (match != null && match.host != computer.host) {
                    changed = true
                    computer.copy(host = match.host)
                } else {
                    computer
                }
            }

            return if (changed) updated else computers
        }

        private fun isPrivateIpv4(host: String): Boolean {
            val parts = host.split('.')
            if (parts.size != 4) return false
            val bytes = parts.map { part ->
                if (part.isEmpty() || part.length > 3 || (part.length > 1 && part[0] == '0')) {
                    return false
                }
                part.toIntOrNull()?.takeIf { it in 0..255 } ?: return false
            }
            return bytes[0] == 10 ||
                (bytes[0] == 172 && bytes[1] in 16..31) ||
                (bytes[0] == 192 && bytes[1] == 168)
        }
    }
}
