package com.remotepc.control.network

import java.io.IOException
import java.net.DatagramPacket
import java.net.DatagramSocket
import java.net.InetAddress

object WakeOnLanSender {
    private const val PORT = 9

    fun createMagicPacket(macAddress: String): ByteArray {
        val normalized = macAddress.replace(":", "").replace("-", "")
        require(normalized.matches(Regex("[0-9A-Fa-f]{12}"))) {
            "The saved network adapter MAC address is invalid."
        }

        val mac = normalized.chunked(2).map { it.toInt(16).toByte() }
        return ByteArray(6 + 16 * mac.size).also { packet ->
            packet.fill(0xFF.toByte(), 0, 6)
            for (index in 6 until packet.size) {
                packet[index] = mac[(index - 6) % mac.size]
            }
        }
    }

    fun send(macAddress: String, broadcastAddress: String) {
        require(isPrivateIpv4(broadcastAddress)) {
            "Wake-on-LAN is restricted to the computer's private local subnet."
        }

        val packet = createMagicPacket(macAddress)
        try {
            DatagramSocket().use { socket ->
                socket.broadcast = true
                socket.send(
                    DatagramPacket(
                        packet,
                        packet.size,
                        InetAddress.getByName(broadcastAddress),
                        PORT
                    )
                )
            }
        } catch (exception: IOException) {
            throw IOException("Unable to send the local Wake-on-LAN packet.", exception)
        } finally {
            packet.fill(0)
        }
    }

    private fun isPrivateIpv4(address: String): Boolean {
        val parts = address.split('.')
        if (parts.size != 4) return false
        val bytes = parts.map { part ->
            if (part.isEmpty() || part.length > 3 || (part.length > 1 && part[0] == '0')) return false
            part.toIntOrNull()?.takeIf { it in 0..255 } ?: return false
        }
        return bytes[0] == 10 ||
            (bytes[0] == 172 && bytes[1] in 16..31) ||
            (bytes[0] == 192 && bytes[1] == 168)
    }
}
