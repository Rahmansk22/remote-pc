package com.remotepc.control

import android.content.ContentValues
import android.net.Uri
import android.os.Build
import android.os.Bundle
import android.os.Environment
import android.provider.MediaStore
import android.provider.OpenableColumns
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Button
import androidx.compose.material3.Card
import androidx.compose.material3.CardDefaults
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.Surface
import androidx.compose.material3.TextField
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateSetOf
import androidx.compose.runtime.mutableStateListOf
import androidx.compose.runtime.mutableStateMapOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import com.google.mlkit.vision.codescanner.GmsBarcodeScanning
import com.google.mlkit.vision.codescanner.GmsBarcodeScannerOptions
import com.google.mlkit.vision.barcode.common.Barcode
import com.remotepc.control.background.HeartbeatStore
import com.remotepc.control.background.StatusHeartbeat
import com.remotepc.control.data.DeviceCredentialStore
import com.remotepc.control.data.PairingQr
import com.remotepc.control.data.RemoteCommand
import com.remotepc.control.data.RemoteActivityEntry
import com.remotepc.control.data.RemoteComputer
import com.remotepc.control.data.RemoteFileEntry
import com.remotepc.control.data.RemoteStatus
import com.remotepc.control.network.LocalAgentClient
import com.remotepc.control.network.MdnsDiscovery
import com.remotepc.control.ui.RemoteWorkspaceScreen
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.delay
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import org.json.JSONException
import org.json.JSONObject
import java.io.IOException
import java.text.DateFormat
import java.util.Date
import java.util.UUID

class MainActivity : ComponentActivity() {
    private val devices = mutableStateListOf<RemoteComputer>()
    private val statuses = mutableStateMapOf<String, RemoteStatus>()
    private val statusErrors = mutableStateMapOf<String, String>()
    private val loadingIds = mutableStateMapOf<String, Boolean>()
    private val activityEntries = mutableStateMapOf<String, List<RemoteActivityEntry>>()
    private val activityErrors = mutableStateMapOf<String, String>()
    private val activityLoadingIds = mutableStateSetOf<String>()
    private val client = LocalAgentClient()
    private val activityScope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
    private var statusRefreshJob: Job? = null
    private lateinit var credentialStore: DeviceCredentialStore
    private lateinit var heartbeatStore: HeartbeatStore
    private var discoveryAttempted = false

    private var message by mutableStateOf<String?>(null)
    private var backgroundCheckText by mutableStateOf<String?>(null)
    private var scanning by mutableStateOf(false)
    private var pairingQr by mutableStateOf<PairingQr?>(null)
    private var commandConfirmation by mutableStateOf<Pair<RemoteComputer, RemoteCommand>?>(null)
    private var renameTarget by mutableStateOf<RemoteComputer?>(null)
    private var renameText by mutableStateOf("")
    private var activeRemoteComputer by mutableStateOf<RemoteComputer?>(null)
    private var pendingUploadRequest by mutableStateOf<Triple<RemoteComputer, String, () -> Unit>?>(null)

    private val uploadFilePicker = registerForActivityResult(ActivityResultContracts.GetContent()) { uri: Uri? ->
        val pending = pendingUploadRequest
        pendingUploadRequest = null
        if (uri != null && pending != null) {
            uploadSelectedUri(pending.first, pending.second, uri, pending.third)
        }
    }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        credentialStore = DeviceCredentialStore(applicationContext)
        heartbeatStore = HeartbeatStore(applicationContext)
        try {
            devices.addAll(credentialStore.load())
        } catch (exception: Exception) {
            message = "Could not unlock saved computer credentials: ${exception.message ?: "storage error"}"
        }

        StatusHeartbeat.schedule(applicationContext)
        refreshBackgroundCheckText()

        setContent {
            MaterialTheme {
                Surface(
                    modifier = Modifier.fillMaxSize(),
                    color = MaterialTheme.colorScheme.background
                ) {
                    val openComputer = activeRemoteComputer
                    if (openComputer != null) {
                        RemoteWorkspaceScreen(
                            computer = openComputer,
                            status = statuses[openComputer.deviceId],
                            client = client,
                            onBack = { activeRemoteComputer = null },
                            onPowerCommand = ::requestCommand,
                            onDownloadFile = ::downloadFileToDevice,
                            onRequestUpload = { computer, dir, onComplete ->
                                pendingUploadRequest = Triple(computer, dir, onComplete)
                                uploadFilePicker.launch("*/*")
                            }
                        )
                    } else {
                        Dashboard(
                            devices = devices,
                            statuses = statuses,
                            statusErrors = statusErrors,
                            loadingIds = loadingIds,
                            activityEntries = activityEntries,
                            activityErrors = activityErrors,
                            activityLoadingIds = activityLoadingIds,
                            message = message,
                            backgroundCheck = backgroundCheckText,
                            scanning = scanning,
                            onScan = ::launchScanner,
                            onOpenRemote = { computer -> activeRemoteComputer = computer },
                            onRefresh = ::refreshStatus,
                            onActivity = ::refreshActivity,
                            onCommand = ::requestCommand,
                            onRename = { computer ->
                                renameTarget = computer
                                renameText = computer.displayName ?: computer.computerName
                            },
                            onRemove = ::removeComputer,
                            onDismissMessage = { message = null }
                        )
                    }

                    pairingQr?.let { qr ->
                        AlertDialog(
                            onDismissRequest = { pairingQr = null },
                            title = { Text("Pair this computer?") },
                            text = {
                                Text(
                                    "Computer: ${qr.computerName}\n" +
                                        "Local address: ${qr.host}:${qr.port}\n\n" +
                                        "Only continue if this matches the Windows laptop you are pairing."
                                )
                            },
                            confirmButton = {
                                Button(onClick = {
                                    pairingQr = null
                                    beginPairing(qr)
                                }) {
                                    Text("Request pairing")
                                }
                            },
                            dismissButton = {
                                TextButton(onClick = { pairingQr = null }) {
                                    Text("Cancel")
                                }
                            }
                        )
                    }

                    commandConfirmation?.let { (computer, command) ->
                        AlertDialog(
                            onDismissRequest = { commandConfirmation = null },
                            title = { Text("Confirm ${commandLabel(command)}") },
                            text = {
                                Text("Send ${commandLabel(command)} request to ${computerLabel(computer)}?")
                            },
                            confirmButton = {
                                Button(onClick = {
                                    commandConfirmation = null
                                    executeCommand(computer, command, confirmed = true)
                                }) {
                                    Text("Confirm")
                                }
                            },
                            dismissButton = {
                                TextButton(onClick = { commandConfirmation = null }) {
                                    Text("Cancel")
                                }
                            }
                        )
                    }

                    renameTarget?.let { computer ->
                        AlertDialog(
                            onDismissRequest = { renameTarget = null },
                            title = { Text("Rename computer") },
                            text = {
                                TextField(
                                    value = renameText,
                                    onValueChange = { renameText = it.take(64) },
                                    label = { Text("Computer name") },
                                    singleLine = true
                                )
                            },
                            confirmButton = {
                                Button(
                                    onClick = {
                                        renameTarget = null
                                        renameComputer(computer, renameText)
                                    },
                                    enabled = renameText.isNotBlank()
                                ) {
                                    Text("Save")
                                }
                            },
                            dismissButton = {
                                TextButton(onClick = { renameTarget = null }) { Text("Cancel") }
                            }
                        )
                    }
                }
            }
        }
    }

    override fun onDestroy() {
        activityScope.cancel()
        super.onDestroy()
    }

    override fun onResume() {
        super.onResume()
        refreshBackgroundCheckText()
        if (!discoveryAttempted) {
            discoveryAttempted = true
            discoverSavedComputers()
        } else {
            devices.toList().forEach(::refreshStatus)
        }

        statusRefreshJob?.cancel()
        statusRefreshJob = activityScope.launch {
            while (isActive) {
                delay(STATUS_REFRESH_INTERVAL_MILLIS)
                devices.toList().forEach(::refreshStatus)
            }
        }
    }

    override fun onPause() {
        statusRefreshJob?.cancel()
        statusRefreshJob = null
        super.onPause()
    }

    private fun discoverSavedComputers() {
        val snapshot = devices.toList()
        if (snapshot.isEmpty()) {
            return
        }

        activityScope.launch {
            val discovered = withContext(Dispatchers.IO) {
                try {
                    MdnsDiscovery(applicationContext).discover()
                } catch (exception: CancellationException) {
                    throw exception
                } catch (_: Exception) {
                    emptyList()
                }
            }
            val updatedById = MdnsDiscovery.resolveSavedComputers(snapshot, discovered)
                .associateBy { it.deviceId }

            var changed = false
            for (index in devices.indices) {
                val current = devices[index]
                val replacement = updatedById[current.deviceId] ?: continue
                if (replacement != current) {
                    devices[index] = replacement
                    changed = true
                }
            }

            if (changed) {
                try {
                    withContext(Dispatchers.IO) { credentialStore.save(devices.toList()) }
                } catch (exception: CancellationException) {
                    throw exception
                } catch (_: Exception) {
                    // Keep the refreshed address for this session.
                }
            }

            devices.toList().forEach(::refreshStatus)
        }
    }

    private fun refreshBackgroundCheckText() {
        val lastCheck = heartbeatStore.lastCheckMillis()
        backgroundCheckText = if (lastCheck <= 0L) {
            "Background status checks run about every 15 minutes while the app is closed."
        } else {
            val onlineCount = heartbeatStore.onlineDeviceIds().size
            val formattedTime = DateFormat
                .getDateTimeInstance(DateFormat.SHORT, DateFormat.SHORT)
                .format(Date(lastCheck))
            "Last background check: $formattedTime  ·  $onlineCount of ${devices.size} online"
        }
    }

    private fun launchScanner() {
        if (scanning) return
        scanning = true
        val options = GmsBarcodeScannerOptions.Builder()
            .setBarcodeFormats(Barcode.FORMAT_QR_CODE)
            .build()
        GmsBarcodeScanning.getClient(this, options)
            .startScan()
            .addOnSuccessListener { barcode ->
                scanning = false
                val raw = barcode.rawValue
                if (raw.isNullOrBlank()) {
                    message = "The QR code did not contain pairing information."
                    return@addOnSuccessListener
                }

                pairingQr = try {
                    parsePairingQr(raw)
                } catch (exception: IllegalArgumentException) {
                    message = exception.message ?: "This is not a valid local pairing code."
                    null
                } catch (exception: JSONException) {
                    message = "The scanned QR code is not valid Remote PC Control pairing data."
                    null
                }
            }
            .addOnCanceledListener {
                scanning = false
            }
            .addOnFailureListener { exception ->
                scanning = false
                message = "QR scanner failed: ${exception.message ?: "Google Play services unavailable"}"
            }
    }

    private fun parsePairingQr(raw: String): PairingQr {
        val json = JSONObject(raw)
        return PairingQr(
            version = json.getInt("version"),
            computerName = json.getString("computerName"),
            host = json.getString("host"),
            port = json.getInt("port"),
            certificateSha256 = json.getString("certificateSha256"),
            pairingToken = json.getString("pairingToken"),
            expiresAtUnixSeconds = json.getLong("expiresAtUnixSeconds")
        )
    }

    private fun beginPairing(qr: PairingQr) {
        if (devices.any { it.host == qr.host && it.port == qr.port }) {
            message = "This computer is already saved on this phone."
            return
        }

        activityScope.launch {
            message = "Requesting approval from ${qr.computerName}..."
            try {
                val deviceId = UUID.randomUUID().toString().replace("-", "")
                val keyBase64 = client.newDeviceKeyBase64()
                val approvalId = withContext(Dispatchers.IO) {
                    client.pair(qr, deviceName(), deviceId, keyBase64)
                }

                val deadline = System.currentTimeMillis() + PAIRING_TIMEOUT_MILLIS
                var decision = "pending"
                while (decision == "pending" && System.currentTimeMillis() < deadline) {
                    delay(PAIRING_POLL_INTERVAL_MILLIS)
                    decision = withContext(Dispatchers.IO) {
                        client.getPairingDecision(qr, approvalId)
                    }
                }

                when (decision) {
                    "approved" -> {
                        val computer = RemoteComputer(
                            deviceId = deviceId,
                            computerName = qr.computerName,
                            host = qr.host,
                            port = qr.port,
                            certificateSha256 = qr.certificateSha256,
                            keyBase64 = keyBase64,
                            addedAtMillis = System.currentTimeMillis()
                        )
                        val updated = devices.toList() + computer
                        withContext(Dispatchers.IO) { credentialStore.save(updated) }
                        devices.add(computer)
                        message = "${qr.computerName} paired securely."
                        refreshBackgroundCheckText()
                        refreshStatus(computer)
                    }

                    "rejected" -> message = "Pairing was rejected on the Windows laptop."
                    "expired" -> message = "The pairing request expired. Create a new code on Windows."
                    else -> message = "Pairing timed out. Create a new code and try again."
                }
            } catch (exception: CancellationException) {
                throw exception
            } catch (exception: Exception) {
                message = "Pairing failed: ${exception.message ?: "check the Wi-Fi connection and try again"}"
            }
        }
    }

    private fun deviceName(): String {
        val rawName = "${android.os.Build.MANUFACTURER} ${android.os.Build.MODEL}".trim()
        return rawName.filterNot(Char::isISOControl).take(64).ifBlank { "Android phone" }
    }

    private fun refreshStatus(computer: RemoteComputer) {
        if (loadingIds[computer.deviceId] == true) return
        loadingIds[computer.deviceId] = true
        activityScope.launch {
            try {
                val status = withContext(Dispatchers.IO) { client.getStatus(computer) }
                if (status.macAddress != null && status.broadcastAddress != null) {
                    val updatedComputer = computer.copy(
                        macAddress = status.macAddress,
                        broadcastAddress = status.broadcastAddress
                    )
                    if (updatedComputer != computer) {
                        val updatedDevices = devices.map {
                            if (it.deviceId == computer.deviceId) updatedComputer else it
                        }
                        withContext(Dispatchers.IO) { credentialStore.save(updatedDevices) }
                        val index = devices.indexOfFirst { it.deviceId == computer.deviceId }
                        if (index >= 0) {
                            devices[index] = updatedComputer
                        }
                    }
                }
                statuses[computer.deviceId] = status
                statusErrors.remove(computer.deviceId)
            } catch (exception: CancellationException) {
                throw exception
            } catch (exception: Exception) {
                statusErrors[computer.deviceId] =
                    exception.message ?: "Could not connect. Confirm both devices are on the same trusted Wi-Fi."
            } finally {
                loadingIds.remove(computer.deviceId)
            }
        }
    }

    private fun refreshActivity(computer: RemoteComputer) {
        if (computer.deviceId in activityLoadingIds) return
        activityLoadingIds.add(computer.deviceId)
        activityScope.launch {
            try {
                val entries = withContext(Dispatchers.IO) { client.getActivity(computer) }
                activityEntries[computer.deviceId] = entries
                activityErrors.remove(computer.deviceId)
            } catch (exception: CancellationException) {
                throw exception
            } catch (exception: Exception) {
                activityErrors[computer.deviceId] =
                    exception.message ?: "Could not retrieve activity history."
            } finally {
                activityLoadingIds.remove(computer.deviceId)
            }
        }
    }

    private fun requestCommand(computer: RemoteComputer, command: RemoteCommand) {
        if (loadingIds[computer.deviceId] == true) return
        if (command.requiresConfirmation) {
            commandConfirmation = computer to command
        } else {
            executeCommand(computer, command, confirmed = false)
        }
    }

    private fun executeCommand(computer: RemoteComputer, command: RemoteCommand, confirmed: Boolean) {
        loadingIds[computer.deviceId] = true
        activityScope.launch {
            try {
                withContext(Dispatchers.IO) {
                    if (command == RemoteCommand.WakeOnLan) {
                        client.sendWakeOnLan(computer)
                    } else {
                        client.sendCommand(computer, command, confirmed)
                    }
                }
                message = if (command == RemoteCommand.WakeOnLan) {
                    "Wake packet sent to ${computerLabel(computer)}; waking depends on its network and power settings."
                } else {
                    "${commandLabel(command)} request accepted by ${computerLabel(computer)}."
                }
            } catch (exception: CancellationException) {
                throw exception
            } catch (exception: Exception) {
                message = "${commandLabel(command)} failed: ${exception.message ?: "the laptop did not accept the request"}"
            } finally {
                loadingIds.remove(computer.deviceId)
            }
        }
    }

    private fun removeComputer(computer: RemoteComputer) {
        activityScope.launch {
            try {
                val updated = devices.filterNot { it.deviceId == computer.deviceId }
                withContext(Dispatchers.IO) { credentialStore.save(updated) }
                devices.removeAll { it.deviceId == computer.deviceId }
                statuses.remove(computer.deviceId)
                statusErrors.remove(computer.deviceId)
                activityEntries.remove(computer.deviceId)
                activityErrors.remove(computer.deviceId)
                activityLoadingIds.remove(computer.deviceId)
                message = "${computerLabel(computer)} removed from this phone. Revoke this phone on Windows to disable its access."
                refreshBackgroundCheckText()
            } catch (exception: Exception) {
                message = "Unable to remove the computer: ${exception.message ?: "credential storage failed"}"
            }
        }
    }

    private fun renameComputer(computer: RemoteComputer, requestedName: String) {
        val name = requestedName.filterNot(Char::isISOControl).trim().take(64)
        if (name.isBlank()) {
            message = "Computer name cannot be empty."
            return
        }

        activityScope.launch {
            try {
                val renamed = computer.copy(displayName = name)
                val updated = devices.map { current ->
                    if (current.deviceId == computer.deviceId) renamed else current
                }
                withContext(Dispatchers.IO) { credentialStore.save(updated) }
                val index = devices.indexOfFirst { it.deviceId == computer.deviceId }
                if (index >= 0) {
                    devices[index] = renamed
                }
                message = "Computer renamed to $name."
            } catch (exception: CancellationException) {
                throw exception
            } catch (exception: Exception) {
                message = "Unable to rename the computer: ${exception.message ?: "credential storage failed"}"
            }
        }
    }

    private fun downloadFileToDevice(computer: RemoteComputer, entry: RemoteFileEntry) {
        activityScope.launch {
            try {
                val bytes = withContext(Dispatchers.IO) { client.downloadFile(computer, entry.fullPath) }
                withContext(Dispatchers.IO) { saveBytesToDownloads(entry.name, bytes) }
                message = "Downloaded ${entry.name} to Downloads."
            } catch (exception: CancellationException) {
                throw exception
            } catch (exception: Exception) {
                message = "Download failed: ${exception.message ?: "unknown error"}"
            }
        }
    }

    private fun saveBytesToDownloads(fileName: String, bytes: ByteArray) {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
            val values = ContentValues().apply {
                put(MediaStore.Downloads.DISPLAY_NAME, fileName)
                put(MediaStore.Downloads.MIME_TYPE, "application/octet-stream")
                put(MediaStore.Downloads.RELATIVE_PATH, Environment.DIRECTORY_DOWNLOADS)
            }
            val uri = contentResolver.insert(MediaStore.Downloads.EXTERNAL_CONTENT_URI, values)
                ?: throw IOException("Could not create download entry.")
            contentResolver.openOutputStream(uri)?.use { it.write(bytes) }
                ?: throw IOException("Could not write downloaded file.")
        } else {
            @Suppress("DEPRECATION")
            val dir = Environment.getExternalStoragePublicDirectory(Environment.DIRECTORY_DOWNLOADS)
            dir.mkdirs()
            java.io.File(dir, fileName).writeBytes(bytes)
        }
    }

    private fun uploadSelectedUri(
        computer: RemoteComputer,
        directoryPath: String,
        uri: Uri,
        onComplete: () -> Unit
    ) {
        activityScope.launch {
            try {
                val (fileName, bytes) = withContext(Dispatchers.IO) {
                    val name = queryFileName(uri) ?: "upload_${System.currentTimeMillis()}"
                    val data = contentResolver.openInputStream(uri)?.use { it.readBytes() }
                        ?: throw IOException("Could not read selected file.")
                    if (data.size > 25 * 1024 * 1024) {
                        throw IOException("File exceeds 25 MiB upload limit.")
                    }
                    name to data
                }
                val resultMsg = withContext(Dispatchers.IO) {
                    client.uploadFile(computer, directoryPath, fileName, bytes)
                }
                message = resultMsg
                onComplete()
            } catch (exception: CancellationException) {
                throw exception
            } catch (exception: Exception) {
                message = "Upload failed: ${exception.message ?: "unknown error"}"
            }
        }
    }

    private fun queryFileName(uri: Uri): String? {
        contentResolver.query(uri, arrayOf(OpenableColumns.DISPLAY_NAME), null, null, null)?.use { cursor ->
            if (cursor.moveToFirst()) {
                val idx = cursor.getColumnIndex(OpenableColumns.DISPLAY_NAME)
                if (idx >= 0) return cursor.getString(idx)
            }
        }
        return uri.lastPathSegment?.substringAfterLast('/')
    }

    private fun computerLabel(computer: RemoteComputer): String =
        computer.displayName?.takeIf(String::isNotBlank) ?: computer.computerName

    private fun commandLabel(command: RemoteCommand): String = when (command) {
        RemoteCommand.Lock -> "Lock"
        RemoteCommand.Sleep -> "Sleep"
        RemoteCommand.ShutDown -> "Shut down"
        RemoteCommand.Restart -> "Restart"
        RemoteCommand.WakeOnLan -> "Wake"
    }

    @androidx.compose.runtime.Composable
    private fun Dashboard(
        devices: List<RemoteComputer>,
        statuses: Map<String, RemoteStatus>,
        statusErrors: Map<String, String>,
        loadingIds: Map<String, Boolean>,
        activityEntries: Map<String, List<RemoteActivityEntry>>,
        activityErrors: Map<String, String>,
        activityLoadingIds: Set<String>,
        message: String?,
        backgroundCheck: String?,
        scanning: Boolean,
        onScan: () -> Unit,
        onOpenRemote: (RemoteComputer) -> Unit,
        onRefresh: (RemoteComputer) -> Unit,
        onActivity: (RemoteComputer) -> Unit,
        onCommand: (RemoteComputer, RemoteCommand) -> Unit,
        onRename: (RemoteComputer) -> Unit,
        onRemove: (RemoteComputer) -> Unit,
        onDismissMessage: () -> Unit
    ) {
        Column(
            modifier = Modifier
                .fillMaxSize()
                .verticalScroll(rememberScrollState())
                .padding(horizontal = 20.dp, vertical = 28.dp),
            verticalArrangement = Arrangement.spacedBy(16.dp)
        ) {
            Text(
                "Remote PC Control",
                style = MaterialTheme.typography.headlineMedium,
                fontWeight = FontWeight.Bold
            )
            Text(
                "Manage paired Windows computers on your trusted local Wi-Fi.",
                style = MaterialTheme.typography.bodyLarge
            )
            if (backgroundCheck != null) {
                Text(
                    backgroundCheck,
                    style = MaterialTheme.typography.bodySmall,
                    color = MaterialTheme.colorScheme.onSurfaceVariant
                )
            }

            Button(
                onClick = onScan,
                enabled = !scanning,
                modifier = Modifier.fillMaxWidth()
            ) {
                if (scanning) {
                    CircularProgressIndicator(
                        modifier = Modifier
                            .padding(end = 10.dp)
                            .height(18.dp),
                        strokeWidth = 2.dp
                    )
                }
                Text(if (scanning) "Opening QR scanner..." else "Add computer with QR code")
            }

            if (message != null) {
                Card(
                    colors = CardDefaults.cardColors(containerColor = MaterialTheme.colorScheme.secondaryContainer),
                    modifier = Modifier.fillMaxWidth()
                ) {
                    Row(
                        modifier = Modifier.padding(12.dp),
                        verticalAlignment = Alignment.CenterVertically
                    ) {
                        Text(message, modifier = Modifier.weight(1f))
                        TextButton(onClick = onDismissMessage) { Text("Dismiss") }
                    }
                }
            }

            Text("Computers (${devices.size})", style = MaterialTheme.typography.titleLarge)
            if (devices.isEmpty()) {
                Card(modifier = Modifier.fillMaxWidth()) {
                    Text(
                        "No computers paired yet. On Windows, enable local control, create a pairing QR, then scan it here.",
                        modifier = Modifier.padding(16.dp)
                    )
                }
            }

            devices.forEach { computer ->
                ComputerCard(
                    computer = computer,
                    status = statuses[computer.deviceId],
                    error = statusErrors[computer.deviceId],
                    loading = loadingIds[computer.deviceId] == true,
                    activity = activityEntries[computer.deviceId],
                    activityError = activityErrors[computer.deviceId],
                    activityLoading = computer.deviceId in activityLoadingIds,
                    onOpenRemote = { onOpenRemote(computer) },
                    onRefresh = { onRefresh(computer) },
                    onActivity = { onActivity(computer) },
                    onCommand = { command -> onCommand(computer, command) },
                    onRename = { onRename(computer) },
                    onRemove = { onRemove(computer) }
                )
            }

            Spacer(Modifier.height(8.dp))
            Text(
                "Commands use certificate-pinned HTTPS and paired-device authentication. Internet relay is not enabled.",
                style = MaterialTheme.typography.bodySmall,
                color = MaterialTheme.colorScheme.onSurfaceVariant
            )
        }
    }

    @androidx.compose.runtime.Composable
    private fun ComputerCard(
        computer: RemoteComputer,
        status: RemoteStatus?,
        error: String?,
        loading: Boolean,
        activity: List<RemoteActivityEntry>?,
        activityError: String?,
        activityLoading: Boolean,
        onOpenRemote: () -> Unit,
        onRefresh: () -> Unit,
        onActivity: () -> Unit,
        onCommand: (RemoteCommand) -> Unit,
        onRename: () -> Unit,
        onRemove: () -> Unit
    ) {
        Card(
            modifier = Modifier.fillMaxWidth(),
            colors = CardDefaults.cardColors(containerColor = MaterialTheme.colorScheme.surfaceContainer)
        ) {
            Column(
                modifier = Modifier.padding(16.dp),
                verticalArrangement = Arrangement.spacedBy(10.dp)
            ) {
                Row(verticalAlignment = Alignment.CenterVertically) {
                    Column(modifier = Modifier.weight(1f)) {
                        Text(computerLabel(computer), style = MaterialTheme.typography.titleMedium, fontWeight = FontWeight.SemiBold)
                        Text("${computer.host}:${computer.port}", style = MaterialTheme.typography.bodySmall)
                    }
                    val online = status != null && error == null
                    Text(
                        if (loading) "Connecting..." else if (online) "Online" else "Offline",
                        color = if (online) MaterialTheme.colorScheme.primary else MaterialTheme.colorScheme.error
                    )
                }

                when {
                    status != null -> {
                        Text(status.windowsVersion, style = MaterialTheme.typography.bodyMedium)
                        Text(
                            "Battery: ${status.batteryPercent?.let { "$it%" } ?: "Not available"}",
                            style = MaterialTheme.typography.bodyMedium
                        )
                        Text("Updated: ${status.capturedAt}", style = MaterialTheme.typography.bodySmall)
                    }
                }
                if (error != null) {
                    Text(error, color = MaterialTheme.colorScheme.error, style = MaterialTheme.typography.bodySmall)
                }

                Button(
                    onClick = onOpenRemote,
                    modifier = Modifier.fillMaxWidth()
                ) {
                    Text("Open Full Remote")
                }

                Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    OutlinedButton(onClick = onRefresh, enabled = !loading) { Text("Refresh") }
                    TextButton(onClick = onActivity, enabled = !activityLoading) {
                        Text(if (activityLoading) "Loading..." else "Activity")
                    }
                }
                Button(
                    onClick = onOpenRemote,
                    modifier = Modifier.fillMaxWidth()
                ) {
                    Text("Open Full Remote")
                }

                Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    TextButton(onClick = onRename, enabled = !loading) { Text("Rename") }
                    TextButton(onClick = onRemove, enabled = !loading) { Text("Remove") }
                }

                if (activityError != null) {
                    Text(activityError, color = MaterialTheme.colorScheme.error, style = MaterialTheme.typography.bodySmall)
                }
                if (activity != null) {
                    Text("Recent activity", style = MaterialTheme.typography.titleSmall, fontWeight = FontWeight.SemiBold)
                    if (activity.isEmpty()) {
                        Text("No activity recorded yet.", style = MaterialTheme.typography.bodySmall)
                    } else {
                        activity.asReversed().forEach { entry ->
                            Text(
                                "${entry.timestamp}  ${entry.operation} — ${entry.outcome}",
                                style = MaterialTheme.typography.bodySmall
                            )
                        }
                    }
                }

                Column(verticalArrangement = Arrangement.spacedBy(4.dp)) {
                    Button(
                    onClick = onOpenRemote,
                    modifier = Modifier.fillMaxWidth()
                ) {
                    Text("Open Full Remote")
                }

                Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                        OutlinedButton(onClick = { onCommand(RemoteCommand.Lock) }, enabled = !loading) {
                            Text("Lock")
                        }
                        OutlinedButton(onClick = { onCommand(RemoteCommand.Sleep) }, enabled = !loading) {
                            Text("Sleep")
                        }
                        OutlinedButton(
                            onClick = { onCommand(RemoteCommand.WakeOnLan) },
                            enabled = !loading && computer.macAddress != null && computer.broadcastAddress != null
                        ) {
                            Text("Wake")
                        }
                    }
                    Button(
                    onClick = onOpenRemote,
                    modifier = Modifier.fillMaxWidth()
                ) {
                    Text("Open Full Remote")
                }

                Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                        OutlinedButton(onClick = { onCommand(RemoteCommand.ShutDown) }, enabled = !loading) {
                            Text("Shut down")
                        }
                        OutlinedButton(onClick = { onCommand(RemoteCommand.Restart) }, enabled = !loading) {
                            Text("Restart")
                        }
                    }
                }
            }
        }
    }

    private companion object {
        const val PAIRING_TIMEOUT_MILLIS = 5 * 60 * 1000L
        const val PAIRING_POLL_INTERVAL_MILLIS = 1_000L
        const val STATUS_REFRESH_INTERVAL_MILLIS = 30_000L
    }
}
