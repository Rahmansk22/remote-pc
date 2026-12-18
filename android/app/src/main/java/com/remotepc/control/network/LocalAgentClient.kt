package com.remotepc.control.network

import com.remotepc.control.data.AgentCapabilities
import com.remotepc.control.data.MediaCommand
import com.remotepc.control.data.PairingQr
import com.remotepc.control.data.RemoteAppShortcut
import com.remotepc.control.data.RemoteCommand
import com.remotepc.control.data.RemoteActivityEntry
import com.remotepc.control.data.RemoteComputer
import com.remotepc.control.data.RemoteFileEntry
import com.remotepc.control.data.RemoteFileList
import com.remotepc.control.data.RemoteProcessInfo
import com.remotepc.control.data.RemoteStatus
import com.remotepc.control.data.ScreenFrameResult
import com.remotepc.control.data.TerminalResult
import org.json.JSONArray
import org.json.JSONObject
import org.json.JSONException
import java.io.ByteArrayOutputStream
import java.io.EOFException
import java.io.IOException
import java.net.ConnectException
import java.net.HttpURLConnection
import java.net.Proxy
import java.net.SocketException
import java.net.SocketTimeoutException
import java.net.URL
import java.net.URLEncoder
import java.nio.charset.StandardCharsets
import java.security.SecureRandom
import java.security.MessageDigest
import java.security.cert.X509Certificate
import java.util.UUID
import javax.net.ssl.HttpsURLConnection
import javax.net.ssl.SSLContext
import javax.net.ssl.TrustManager
import javax.net.ssl.X509TrustManager

class LocalAgentClient {
    fun pair(qr: PairingQr, deviceName: String, deviceId: String, keyBase64: String): String {
        validatePairingQr(qr)
        val body = JSONObject()
            .put("pairingToken", qr.pairingToken)
            .put("deviceId", deviceId)
            .put("deviceName", deviceName)
            .put("keyBase64", keyBase64)
            .toString()
            .toByteArray(StandardCharsets.UTF_8)
        val response = request(
            host = qr.host,
            port = qr.port,
            pin = qr.certificateSha256,
            path = "/v1/pair/request",
            method = "POST",
            body = body
        )
        if (response.statusCode != HttpURLConnection.HTTP_ACCEPTED) {
            throw AgentRequestException(response.statusCode, response.bodyText())
        }
        return JSONObject(response.bodyText()).getString("approvalId")
    }

    fun getPairingDecision(qr: PairingQr, approvalId: String): String {
        validatePairingQr(qr)
        require(approvalId.matches(Regex("[A-Za-z0-9_-]{40,64}"))) { "Invalid approval request." }
        val response = request(
            host = qr.host,
            port = qr.port,
            pin = qr.certificateSha256,
            path = "/v1/pair/result/$approvalId",
            method = "GET",
            body = ByteArray(0)
        )
        if (response.statusCode != HttpURLConnection.HTTP_OK) {
            throw AgentRequestException(response.statusCode, response.bodyText())
        }
        return JSONObject(response.bodyText()).getString("state")
    }

    fun getStatus(computer: RemoteComputer): RemoteStatus {
        val body = ByteArray(0)
        val response = authenticatedRequest(computer, "/v1/status", body)
        if (response.statusCode != HttpURLConnection.HTTP_OK) {
            throw AgentRequestException(response.statusCode, response.bodyText())
        }
        val json = JSONObject(response.bodyText())
        val networks = json.optJSONArray("networks")
        var macAddress: String? = null
        var broadcastAddress: String? = null
        if (networks != null) {
            for (index in 0 until networks.length()) {
                val network = networks.getJSONObject(index)
                if (network.optString("address") == computer.host) {
                    macAddress = network.optString("macAddress").takeIf(String::isNotBlank)
                    broadcastAddress = network.optString("broadcastAddress").takeIf(String::isNotBlank)
                    break
                }
            }
        }
        val capJson = json.optJSONObject("capabilities")
        val capabilities = capJson?.let {
            AgentCapabilities(
                input = it.optBoolean("input", false),
                media = it.optBoolean("media", false),
                files = it.optBoolean("files", false),
                screen = it.optBoolean("screen", false),
                appsAndProcesses = it.optBoolean("appsAndProcesses", false),
                terminal = it.optBoolean("terminal", false)
            )
        }
        return RemoteStatus(
            computerName = json.getString("computerName"),
            windowsVersion = json.getString("windowsVersion"),
            batteryPercent = if (json.isNull("batteryPercent")) null else json.getInt("batteryPercent"),
            capturedAt = json.getString("capturedAt"),
            macAddress = macAddress,
            broadcastAddress = broadcastAddress,
            capabilities = capabilities
        )
    }

    fun getActivity(computer: RemoteComputer): List<RemoteActivityEntry> {
        val response = authenticatedRequest(computer, "/v1/activity", ByteArray(0))
        if (response.statusCode != HttpURLConnection.HTTP_OK) {
            throw AgentRequestException(response.statusCode, response.bodyText())
        }

        val records = JSONObject(response.bodyText()).getJSONArray("records")
        return List(records.length()) { index ->
            val record = records.getJSONObject(index)
            RemoteActivityEntry(
                timestamp = record.getString("timestamp"),
                operation = record.getString("operation"),
                outcome = record.getString("outcome")
            )
        }
    }

    fun sendCommand(computer: RemoteComputer, command: RemoteCommand, confirmed: Boolean) {
        require(command != RemoteCommand.WakeOnLan) {
            "Wake-on-LAN uses the saved local network adapter address."
        }
        require(!command.requiresConfirmation || confirmed) {
            "This operation requires explicit confirmation."
        }

        val requestId = UUID.randomUUID().toString().replace("-", "")
        val body = JSONObject()
            .put("action", command.wireName)
            .put("requestId", requestId)
            .put("confirmed", confirmed)
            .toString()
            .toByteArray(StandardCharsets.UTF_8)
        val response = try {
            authenticatedRequest(computer, "/v1/commands", body, requestId)
        } catch (firstFailure: IOException) {
            if (!firstFailure.isRetryableNetworkFailure()) {
                throw firstFailure
            }

            try {
                authenticatedRequest(computer, "/v1/commands", body, requestId)
            } catch (retryFailure: IOException) {
                retryFailure.addSuppressed(firstFailure)
                throw retryFailure
            }
        }
        if (response.statusCode != HttpURLConnection.HTTP_ACCEPTED) {
            throw AgentRequestException(response.statusCode, response.bodyText())
        }
    }

    fun sendWakeOnLan(computer: RemoteComputer) {
        val macAddress = computer.macAddress
            ?: throw IOException("Refresh computer status while it is online before using Wake-on-LAN.")
        val broadcastAddress = computer.broadcastAddress
            ?: throw IOException("No local subnet broadcast address is available for this computer.")
        WakeOnLanSender.send(macAddress, broadcastAddress)
    }

    fun sendInputMove(computer: RemoteComputer, dx: Int, dy: Int) {
        sendInputPayload(computer, JSONObject().put("type", "move").put("dx", dx).put("dy", dy))
    }

    fun sendInputAbsoluteClick(computer: RemoteComputer, normX: Double, normY: Double, button: String = "left", action: String = "click") {
        sendInputPayload(
            computer,
            JSONObject()
                .put("type", "click")
                .put("normX", normX)
                .put("normY", normY)
                .put("button", button)
                .put("action", action)
        )
    }

    fun sendInputClick(computer: RemoteComputer, button: String = "left", action: String = "click") {
        sendInputPayload(computer, JSONObject().put("type", "click").put("button", button).put("action", action))
    }

    fun sendInputScroll(computer: RemoteComputer, dx: Int, dy: Int) {
        sendInputPayload(computer, JSONObject().put("type", "scroll").put("dx", dx).put("dy", dy))
    }

    fun sendInputKey(computer: RemoteComputer, key: String, modifiers: List<String> = emptyList()) {
        val payload = JSONObject().put("type", "key").put("key", key)
        if (modifiers.isNotEmpty()) {
            payload.put("modifiers", JSONArray(modifiers))
        }
        sendInputPayload(computer, payload)
    }

    fun sendInputText(computer: RemoteComputer, text: String) {
        sendInputPayload(computer, JSONObject().put("type", "text").put("text", text))
    }

    private fun sendInputPayload(computer: RemoteComputer, payload: JSONObject) {
        val body = payload.toString().toByteArray(StandardCharsets.UTF_8)
        val response = authenticatedRequest(computer, "/v1/input", body)
        if (response.statusCode != HttpURLConnection.HTTP_OK) {
            throw AgentRequestException(response.statusCode, response.bodyText())
        }
    }

    fun sendMedia(computer: RemoteComputer, command: MediaCommand): String {
        val body = JSONObject().put("action", command.wireName).toString().toByteArray(StandardCharsets.UTF_8)
        val response = authenticatedRequest(computer, "/v1/media", body)
        if (response.statusCode != HttpURLConnection.HTTP_OK) {
            throw AgentRequestException(response.statusCode, response.bodyText())
        }
        return JSONObject(response.body).optString("message", "Done")
    }

    fun captureScreen(computer: RemoteComputer, maxWidth: Int = 1280, quality: Int = 55): ScreenFrameResult {
        val body = JSONObject()
            .put("maxWidth", maxWidth)
            .put("quality", quality)
            .toString()
            .toByteArray(StandardCharsets.UTF_8)
        val response = authenticatedRequest(
            computer = computer,
            path = "/v1/screen",
            body = body,
            maxResponseBytes = MAX_SCREEN_BYTES,
            readTimeoutMillis = 10_000
        )
        if (response.statusCode != HttpURLConnection.HTTP_OK) {
            throw AgentRequestException(response.statusCode, response.bodyText())
        }
        val width = response.headers["X-Screen-Width"]?.toIntOrNull() ?: maxWidth
        val height = response.headers["X-Screen-Height"]?.toIntOrNull() ?: 720
        return ScreenFrameResult(response.rawBytes, width, height)
    }

    fun listFiles(computer: RemoteComputer, path: String?): RemoteFileList {
        val body = JSONObject().put("path", path ?: "").toString().toByteArray(StandardCharsets.UTF_8)
        val response = authenticatedRequest(computer, "/v1/files/list", body, maxResponseBytes = MAX_LIST_BYTES)
        if (response.statusCode != HttpURLConnection.HTTP_OK) {
            throw AgentRequestException(response.statusCode, response.bodyText())
        }
        val json = JSONObject(response.body)
        val entriesJson = json.getJSONArray("entries")
        val entries = List(entriesJson.length()) { i ->
            val item = entriesJson.getJSONObject(i)
            RemoteFileEntry(
                name = item.getString("name"),
                fullPath = item.getString("fullPath"),
                isDirectory = item.getBoolean("isDirectory"),
                sizeBytes = item.getLong("sizeBytes"),
                lastModifiedUtc = item.getString("lastModifiedUtc")
            )
        }
        return RemoteFileList(
            currentPath = json.optString("currentPath", ""),
            parentPath = if (json.isNull("parentPath")) null else json.optString("parentPath"),
            entries = entries
        )
    }

    fun openFileOnPc(computer: RemoteComputer, path: String): String {
        val body = JSONObject().put("path", path).toString().toByteArray(StandardCharsets.UTF_8)
        val response = authenticatedRequest(computer, "/v1/files/open", body)
        if (response.statusCode != HttpURLConnection.HTTP_OK) {
            throw AgentRequestException(response.statusCode, response.bodyText())
        }
        return JSONObject(response.body).optString("message", "Opened")
    }

    fun downloadFile(computer: RemoteComputer, path: String): ByteArray {
        val body = JSONObject().put("path", path).toString().toByteArray(StandardCharsets.UTF_8)
        val response = authenticatedRequest(
            computer = computer,
            path = "/v1/files/download",
            body = body,
            maxResponseBytes = MAX_TRANSFER_BYTES,
            readTimeoutMillis = 30_000
        )
        if (response.statusCode != HttpURLConnection.HTTP_OK) {
            throw AgentRequestException(response.statusCode, response.bodyText())
        }
        return response.rawBytes
    }

    fun uploadFile(computer: RemoteComputer, directoryPath: String, fileName: String, content: ByteArray): String {
        val encodedDir = URLEncoder.encode(directoryPath, "UTF-8")
        val encodedName = URLEncoder.encode(fileName, "UTF-8")
        val path = "/v1/files/upload?dir=$encodedDir&name=$encodedName"
        val response = authenticatedRequest(
            computer = computer,
            path = path,
            body = content,
            contentType = "application/octet-stream",
            readTimeoutMillis = 30_000
        )
        if (response.statusCode != HttpURLConnection.HTTP_OK) {
            throw AgentRequestException(response.statusCode, response.bodyText())
        }
        return JSONObject(response.body).optString("message", "Uploaded")
    }

    fun createDirectory(computer: RemoteComputer, parentPath: String, name: String): String {
        val body = JSONObject()
            .put("parentPath", parentPath)
            .put("name", name)
            .toString()
            .toByteArray(StandardCharsets.UTF_8)
        val response = authenticatedRequest(computer, "/v1/files/mkdir", body)
        if (response.statusCode != HttpURLConnection.HTTP_OK) {
            throw AgentRequestException(response.statusCode, response.bodyText())
        }
        return JSONObject(response.body).optString("message", "Folder created")
    }

    fun renameFile(computer: RemoteComputer, path: String, newName: String): String {
        val body = JSONObject()
            .put("path", path)
            .put("newName", newName)
            .toString()
            .toByteArray(StandardCharsets.UTF_8)
        val response = authenticatedRequest(computer, "/v1/files/rename", body)
        if (response.statusCode != HttpURLConnection.HTTP_OK) {
            throw AgentRequestException(response.statusCode, response.bodyText())
        }
        return JSONObject(response.body).optString("message", "Renamed")
    }

    fun deleteFile(computer: RemoteComputer, path: String): String {
        val body = JSONObject().put("path", path).toString().toByteArray(StandardCharsets.UTF_8)
        val response = authenticatedRequest(computer, "/v1/files/delete", body)
        if (response.statusCode != HttpURLConnection.HTTP_OK) {
            throw AgentRequestException(response.statusCode, response.bodyText())
        }
        return JSONObject(response.body).optString("message", "Deleted")
    }

    fun listApps(computer: RemoteComputer): List<RemoteAppShortcut> {
        val response = authenticatedRequest(computer, "/v1/apps/list", ByteArray(0), maxResponseBytes = MAX_LIST_BYTES)
        if (response.statusCode != HttpURLConnection.HTTP_OK) {
            throw AgentRequestException(response.statusCode, response.bodyText())
        }
        val apps = JSONObject(response.body).getJSONArray("apps")
        return List(apps.length()) { i ->
            val item = apps.getJSONObject(i)
            RemoteAppShortcut(item.getString("name"), item.getString("target"))
        }
    }

    fun launchApp(computer: RemoteComputer, target: String): String {
        val body = JSONObject().put("target", target).toString().toByteArray(StandardCharsets.UTF_8)
        val response = authenticatedRequest(computer, "/v1/apps/launch", body)
        if (response.statusCode != HttpURLConnection.HTTP_OK) {
            throw AgentRequestException(response.statusCode, response.bodyText())
        }
        return JSONObject(response.body).optString("message", "Launched")
    }

    fun listProcesses(computer: RemoteComputer): List<RemoteProcessInfo> {
        val response = authenticatedRequest(computer, "/v1/processes/list", ByteArray(0), maxResponseBytes = MAX_LIST_BYTES)
        if (response.statusCode != HttpURLConnection.HTTP_OK) {
            throw AgentRequestException(response.statusCode, response.bodyText())
        }
        val processes = JSONObject(response.body).getJSONArray("processes")
        return List(processes.length()) { i ->
            val item = processes.getJSONObject(i)
            RemoteProcessInfo(
                pid = item.getInt("pid"),
                name = item.getString("name"),
                windowTitle = item.optString("windowTitle", ""),
                memoryMb = item.optDouble("memoryMb", 0.0)
            )
        }
    }

    fun killProcess(computer: RemoteComputer, pid: Int): String {
        val body = JSONObject().put("pid", pid).toString().toByteArray(StandardCharsets.UTF_8)
        val response = authenticatedRequest(computer, "/v1/processes/kill", body)
        if (response.statusCode != HttpURLConnection.HTTP_OK) {
            throw AgentRequestException(response.statusCode, response.bodyText())
        }
        return JSONObject(response.body).optString("message", "Terminated")
    }

    fun execTerminal(computer: RemoteComputer, command: String, workingDirectory: String?): TerminalResult {
        val json = JSONObject().put("command", command)
        if (!workingDirectory.isNullOrBlank()) {
            json.put("workingDirectory", workingDirectory)
        }
        val body = json.toString().toByteArray(StandardCharsets.UTF_8)
        val response = authenticatedRequest(
            computer = computer,
            path = "/v1/terminal/exec",
            body = body,
            maxResponseBytes = MAX_LIST_BYTES,
            readTimeoutMillis = 20_000
        )
        if (response.statusCode != HttpURLConnection.HTTP_OK) {
            throw AgentRequestException(response.statusCode, response.bodyText())
        }
        val result = JSONObject(response.body)
        return TerminalResult(
            exitCode = result.getInt("exitCode"),
            stdout = result.optString("stdout", ""),
            stderr = result.optString("stderr", ""),
            timedOut = result.optBoolean("timedOut", false),
            workingDirectory = result.optString("workingDirectory", "")
        )
    }

    fun newDeviceKeyBase64(): String {
        val key = ByteArray(32)
        SecureRandom().nextBytes(key)
        return android.util.Base64.encodeToString(key, android.util.Base64.NO_WRAP).also { key.fill(0) }
    }

    private fun authenticatedRequest(
        computer: RemoteComputer,
        path: String,
        body: ByteArray,
        requestId: String = UUID.randomUUID().toString().replace("-", ""),
        contentType: String = "application/json",
        maxResponseBytes: Int = MAX_RESPONSE_BYTES,
        readTimeoutMillis: Int = READ_TIMEOUT_MILLIS
    ): HttpResponse {
        val signature = RequestSigner.sign(
            deviceId = computer.deviceId,
            method = "POST",
            pathAndQuery = path,
            timestamp = System.currentTimeMillis() / 1000,
            requestId = requestId,
            keyBase64 = computer.keyBase64,
            body = body
        )

        return request(
            host = computer.host,
            port = computer.port,
            pin = computer.certificateSha256,
            path = path,
            method = "POST",
            body = body,
            headers = mapOf(
                "X-RPC-Device-Id" to signature.deviceId,
                "X-RPC-Timestamp" to signature.timestamp.toString(),
                "X-RPC-Request-Id" to signature.requestId,
                "X-RPC-Body-Sha256" to signature.bodySha256,
                "X-RPC-Signature" to signature.signature
            ),
            contentType = contentType,
            maxResponseBytes = maxResponseBytes,
            readTimeoutMillis = readTimeoutMillis
        )
    }

    private fun request(
        host: String,
        port: Int,
        pin: String,
        path: String,
        method: String,
        body: ByteArray,
        headers: Map<String, String> = emptyMap(),
        contentType: String = "application/json",
        maxResponseBytes: Int = MAX_RESPONSE_BYTES,
        readTimeoutMillis: Int = READ_TIMEOUT_MILLIS
    ): HttpResponse {
        require(path.startsWith("/") && !path.contains("..")) { "Invalid local API path." }
        val url = URL("https://$host:$port$path")
        val connection = url.openConnection(Proxy.NO_PROXY) as HttpsURLConnection
        try {
            connection.sslSocketFactory = pinnedSslContext(pin).socketFactory
            connection.connectTimeout = CONNECT_TIMEOUT_MILLIS
            connection.readTimeout = readTimeoutMillis
            connection.requestMethod = method
            connection.instanceFollowRedirects = false
            connection.setRequestProperty("Accept", "*/*")
            headers.forEach(connection::setRequestProperty)

            if (method == "POST") {
                connection.doOutput = true
                connection.setRequestProperty("Content-Type", contentType)
                connection.setFixedLengthStreamingMode(body.size)
                connection.outputStream.use { it.write(body) }
            }

            val statusCode = connection.responseCode
            val responseStream = if (statusCode in 200..299) {
                connection.inputStream
            } else {
                connection.errorStream
            }
            val responseBytes = responseStream?.use { readBounded(it, maxResponseBytes) } ?: ByteArray(0)
            val responseHeaders = mapOf(
                "X-Screen-Width" to (connection.getHeaderField("X-Screen-Width") ?: ""),
                "X-Screen-Height" to (connection.getHeaderField("X-Screen-Height") ?: "")
            )
            return HttpResponse(statusCode, responseBytes, responseHeaders)
        } finally {
            connection.disconnect()
        }
    }

    private fun pinnedSslContext(expectedPin: String): SSLContext {
        require(expectedPin.matches(Regex("[0-9A-Fa-f]{64}"))) { "Invalid certificate fingerprint." }
        val expectedBytes = expectedPin.chunked(2).map { it.toInt(16).toByte() }.toByteArray()
        val trustManager = object : X509TrustManager {
            override fun checkClientTrusted(chain: Array<out X509Certificate>?, authType: String?) {
                throw IOException("Client certificates are not accepted.")
            }

            override fun checkServerTrusted(chain: Array<out X509Certificate>?, authType: String?) {
                if (chain == null || chain.size != 1) {
                    throw IOException("The local agent certificate chain is invalid.")
                }
                chain[0].checkValidity()
                val actualBytes = MessageDigest.getInstance("SHA-256").digest(chain[0].encoded)
                val matches = MessageDigest.isEqual(actualBytes, expectedBytes)
                actualBytes.fill(0)
                if (!matches) {
                    throw IOException("The local agent certificate fingerprint does not match the pairing code.")
                }
            }

            override fun getAcceptedIssuers(): Array<X509Certificate> = emptyArray()
        }
        return SSLContext.getInstance("TLS").apply {
            init(null, arrayOf<TrustManager>(trustManager), SecureRandom())
        }
    }

    private fun validatePairingQr(qr: PairingQr) {
        require(qr.version == 1) { "This pairing-code version is not supported." }
        require(qr.computerName.isNotBlank() && qr.computerName.length <= 255) {
            "The computer name in the pairing code is invalid."
        }
        require(isPrivateIpv4(qr.host)) { "Pairing is limited to private local-network IPv4 addresses." }
        require(qr.port == 47821) { "The pairing code uses an unsupported local port." }
        require(qr.certificateSha256.matches(Regex("[0-9A-Fa-f]{64}"))) {
            "The pairing code has an invalid certificate fingerprint."
        }
        require(qr.pairingToken.matches(Regex("[A-Za-z0-9_-]{43}"))) {
            "The pairing code has an invalid temporary token."
        }
        require(qr.expiresAtUnixSeconds > System.currentTimeMillis() / 1000) {
            "This pairing code has expired."
        }
    }

    private fun IOException.isRetryableNetworkFailure(): Boolean {
        var current: Throwable? = this
        while (current != null) {
            if (current is SocketTimeoutException ||
                current is ConnectException ||
                current is SocketException ||
                current is EOFException) {
                return true
            }
            current = current.cause
        }
        return false
    }

    private fun isPrivateIpv4(host: String): Boolean {
        val parts = host.split('.')
        if (parts.size != 4) return false
        val bytes = parts.map { part ->
            if (part.isEmpty() || part.length > 3 || (part.length > 1 && part[0] == '0')) return false
            part.toIntOrNull()?.takeIf { it in 0..255 } ?: return false
        }
        return bytes[0] == 10 ||
            (bytes[0] == 172 && bytes[1] in 16..31) ||
            (bytes[0] == 192 && bytes[1] == 168)
    }

    private fun readBounded(input: java.io.InputStream, maxBytes: Int): ByteArray {
        val output = ByteArrayOutputStream()
        val buffer = ByteArray(8192)
        try {
            while (true) {
                val count = input.read(buffer)
                if (count < 0) break
                if (output.size() + count > maxBytes) {
                    throw IOException("The local agent response exceeded the size limit.")
                }
                output.write(buffer, 0, count)
            }
            return output.toByteArray()
        } finally {
            buffer.fill(0)
        }
    }

    private class HttpResponse(
        val statusCode: Int,
        val rawBytes: ByteArray,
        val headers: Map<String, String> = emptyMap()
    ) {
        val body: String by lazy { String(rawBytes, StandardCharsets.UTF_8) }

        fun bodyText(): String = try {
            JSONObject(body).optString("error", "The local agent rejected the request.")
        } catch (_: JSONException) {
            "The local agent rejected the request."
        }
    }

    class AgentRequestException(val statusCode: Int, message: String) : IOException(message)

    private companion object {
        const val CONNECT_TIMEOUT_MILLIS = 5_000
        const val READ_TIMEOUT_MILLIS = 5_000
        const val MAX_RESPONSE_BYTES = 16 * 1024
        const val MAX_LIST_BYTES = 512 * 1024
        const val MAX_SCREEN_BYTES = 5 * 1024 * 1024
        const val MAX_TRANSFER_BYTES = 25 * 1024 * 1024
    }
}
