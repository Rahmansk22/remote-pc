package com.remotepc.control.ui

import android.graphics.BitmapFactory
import androidx.activity.compose.BackHandler
import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.gestures.detectDragGestures
import androidx.compose.foundation.gestures.detectTapGestures
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.aspectRatio
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Button
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.Card
import androidx.compose.material3.CardDefaults
import androidx.compose.material3.FilterChip
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Scaffold
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateListOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.ImageBitmap
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.layout.onSizeChanged
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.IntSize
import androidx.compose.ui.unit.dp
import com.remotepc.control.data.AgentCapabilities
import com.remotepc.control.data.MediaCommand
import com.remotepc.control.data.RemoteAppShortcut
import com.remotepc.control.data.RemoteCommand
import com.remotepc.control.data.RemoteComputer
import com.remotepc.control.data.RemoteFileEntry
import com.remotepc.control.data.RemoteFileList
import com.remotepc.control.data.RemoteProcessInfo
import com.remotepc.control.data.RemoteStatus
import com.remotepc.control.network.LocalAgentClient
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.delay
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import kotlin.math.roundToInt

enum class RemoteTab(val title: String) {
    Input("Input"),
    Media("Media & Power"),
    Screen("Screen"),
    Files("Files"),
    AppsAndTasks("Apps & Tasks"),
    Terminal("Terminal")
}

@Composable
fun RemoteWorkspaceScreen(
    computer: RemoteComputer,
    status: RemoteStatus?,
    client: LocalAgentClient,
    onBack: () -> Unit,
    onPowerCommand: (RemoteComputer, RemoteCommand) -> Unit,
    onDownloadFile: (RemoteComputer, RemoteFileEntry) -> Unit,
    onRequestUpload: (RemoteComputer, String, () -> Unit) -> Unit
) {
    BackHandler(onBack = onBack)

    var selectedTab by remember { mutableStateOf(RemoteTab.Input) }
    var bannerMessage by remember { mutableStateOf<String?>(null) }
    val capabilities = status?.capabilities

    Scaffold(
        topBar = {
            Column(
                modifier = Modifier
                    .fillMaxWidth()
                    .background(MaterialTheme.colorScheme.surface)
                    .padding(horizontal = 16.dp, vertical = 12.dp)
            ) {
                Row(
                    modifier = Modifier.fillMaxWidth(),
                    verticalAlignment = Alignment.CenterVertically
                ) {
                    TextButton(onClick = onBack) { Text("Back") }
                    Column(modifier = Modifier.weight(1f).padding(horizontal = 8.dp)) {
                        Text(
                            computer.displayName?.takeIf(String::isNotBlank) ?: computer.computerName,
                            style = MaterialTheme.typography.titleMedium,
                            fontWeight = FontWeight.Bold,
                            maxLines = 1,
                            overflow = TextOverflow.Ellipsis
                        )
                        Text(
                            "${computer.host}:${computer.port}",
                            style = MaterialTheme.typography.bodySmall,
                            color = MaterialTheme.colorScheme.onSurfaceVariant
                        )
                    }
                }
                Spacer(Modifier.height(6.dp))
                Row(
                    modifier = Modifier
                        .fillMaxWidth()
                        .horizontalScroll(rememberScrollState()),
                    horizontalArrangement = Arrangement.spacedBy(8.dp)
                ) {
                    RemoteTab.entries.forEach { tab ->
                        FilterChip(
                            selected = selectedTab == tab,
                            onClick = { selectedTab = tab },
                            label = { Text(tab.title) }
                        )
                    }
                }
            }
        }
    ) { innerPadding ->
        Column(
            modifier = Modifier
                .fillMaxSize()
                .padding(innerPadding)
                .padding(horizontal = 16.dp, vertical = 8.dp)
        ) {
            if (bannerMessage != null) {
                Card(
                    colors = CardDefaults.cardColors(containerColor = MaterialTheme.colorScheme.secondaryContainer),
                    modifier = Modifier.fillMaxWidth().padding(bottom = 8.dp)
                ) {
                    Row(
                        modifier = Modifier.padding(10.dp),
                        verticalAlignment = Alignment.CenterVertically
                    ) {
                        Text(bannerMessage!!, modifier = Modifier.weight(1f), style = MaterialTheme.typography.bodySmall)
                        TextButton(onClick = { bannerMessage = null }) { Text("Dismiss") }
                    }
                }
            }

            when (selectedTab) {
                RemoteTab.Input -> InputTab(computer, capabilities, client) { bannerMessage = it }
                RemoteTab.Media -> MediaAndPowerTab(computer, capabilities, client, onPowerCommand) { bannerMessage = it }
                RemoteTab.Screen -> ScreenTab(computer, capabilities, client) { bannerMessage = it }
                RemoteTab.Files -> FilesTab(
                    computer = computer,
                    capabilities = capabilities,
                    client = client,
                    onDownloadFile = onDownloadFile,
                    onRequestUpload = onRequestUpload,
                    onMessage = { bannerMessage = it }
                )
                RemoteTab.AppsAndTasks -> AppsAndTasksTab(computer, capabilities, client) { bannerMessage = it }
                RemoteTab.Terminal -> TerminalTab(computer, capabilities, client) { bannerMessage = it }
            }
        }
    }
}

@Composable
private fun CapabilityWarningBanner(enabled: Boolean?, label: String) {
    if (enabled == false) {
        Card(
            colors = CardDefaults.cardColors(containerColor = MaterialTheme.colorScheme.errorContainer),
            modifier = Modifier.fillMaxWidth().padding(bottom = 8.dp)
        ) {
            Text(
                "$label is disabled on the Windows host. Enable it in the Windows Agent window to use this tab.",
                modifier = Modifier.padding(12.dp),
                style = MaterialTheme.typography.bodySmall,
                color = MaterialTheme.colorScheme.onErrorContainer
            )
        }
    }
}

@Composable
private fun InputTab(
    computer: RemoteComputer,
    capabilities: AgentCapabilities?,
    client: LocalAgentClient,
    onMessage: (String) -> Unit
) {
    val scope = rememberCoroutineScope()
    var textInput by remember { mutableStateOf("") }
    var accumDx by remember { mutableStateOf(0f) }
    var accumDy by remember { mutableStateOf(0f) }
    var lastSendAt by remember { mutableStateOf(0L) }

    fun sendAsync(block: suspend () -> Unit) {
        scope.launch {
            try {
                withContext(Dispatchers.IO) { block() }
            } catch (e: Exception) {
                onMessage(e.message ?: "Input failed")
            }
        }
    }

    Column(
        modifier = Modifier.fillMaxSize().verticalScroll(rememberScrollState()),
        verticalArrangement = Arrangement.spacedBy(12.dp)
    ) {
        CapabilityWarningBanner(capabilities?.input, "Mouse & keyboard input")

        // Trackpad surface
        Box(
            modifier = Modifier
                .fillMaxWidth()
                .height(230.dp)
                .clip(RoundedCornerShape(16.dp))
                .background(MaterialTheme.colorScheme.surfaceContainerHigh)
                .border(1.dp, MaterialTheme.colorScheme.outlineVariant, RoundedCornerShape(16.dp))
                .pointerInput(computer.deviceId) {
                    detectTapGestures(
                        onTap = { sendAsync { client.sendInputClick(computer, "left", "click") } },
                        onDoubleTap = { sendAsync { client.sendInputClick(computer, "left", "double") } },
                        onLongPress = { sendAsync { client.sendInputClick(computer, "right", "click") } }
                    )
                }
                .pointerInput(computer.deviceId) {
                    detectDragGestures(
                        onDrag = { change, dragAmount ->
                            change.consume()
                            accumDx += dragAmount.x * 1.4f
                            accumDy += dragAmount.y * 1.4f
                            val now = System.currentTimeMillis()
                            if (now - lastSendAt >= 35L) {
                                val dx = accumDx.roundToInt()
                                val dy = accumDy.roundToInt()
                                if (dx != 0 || dy != 0) {
                                    accumDx -= dx
                                    accumDy -= dy
                                    lastSendAt = now
                                    sendAsync { client.sendInputMove(computer, dx, dy) }
                                }
                            }
                        },
                        onDragEnd = {
                            val dx = accumDx.roundToInt()
                            val dy = accumDy.roundToInt()
                            accumDx = 0f
                            accumDy = 0f
                            if (dx != 0 || dy != 0) {
                                sendAsync { client.sendInputMove(computer, dx, dy) }
                            }
                        }
                    )
                },
            contentAlignment = Alignment.Center
        ) {
            Text(
                "Trackpad\nTap = Left Click • Double-Tap = Double Click • Long-Press = Right Click",
                style = MaterialTheme.typography.bodySmall,
                color = MaterialTheme.colorScheme.onSurfaceVariant,
                modifier = Modifier.padding(16.dp)
            )
        }

        // Mouse buttons + scroll
        Row(modifier = Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
            OutlinedButton(
                onClick = { sendAsync { client.sendInputClick(computer, "left", "click") } },
                modifier = Modifier.weight(1f)
            ) { Text("Left") }
            OutlinedButton(
                onClick = { sendAsync { client.sendInputClick(computer, "middle", "click") } },
                modifier = Modifier.weight(1f)
            ) { Text("Middle") }
            OutlinedButton(
                onClick = { sendAsync { client.sendInputClick(computer, "right", "click") } },
                modifier = Modifier.weight(1f)
            ) { Text("Right") }
        }

        Row(modifier = Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
            OutlinedButton(
                onClick = { sendAsync { client.sendInputScroll(computer, 0, 240) } },
                modifier = Modifier.weight(1f)
            ) { Text("Scroll Up") }
            OutlinedButton(
                onClick = { sendAsync { client.sendInputScroll(computer, 0, -240) } },
                modifier = Modifier.weight(1f)
            ) { Text("Scroll Down") }
        }

        // Keyboard text input
        Row(
            modifier = Modifier.fillMaxWidth(),
            verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.spacedBy(8.dp)
        ) {
            OutlinedTextField(
                value = textInput,
                onValueChange = { textInput = it },
                label = { Text("Type text to PC") },
                modifier = Modifier.weight(1f),
                singleLine = true
            )
            Button(
                onClick = {
                    val toSend = textInput
                    textInput = ""
                    if (toSend.isNotEmpty()) {
                        sendAsync { client.sendInputText(computer, toSend) }
                    }
                }
            ) { Text("Send") }
        }

        // Quick special keys & shortcuts
        Text("Special keys & shortcuts", style = MaterialTheme.typography.titleSmall, fontWeight = FontWeight.SemiBold)
        val keyRows = listOf(
            listOf("ESC" to emptyList<String>(), "TAB" to emptyList(), "WIN" to emptyList(), "BACKSPACE" to emptyList(), "ENTER" to emptyList()),
            listOf("LEFT" to emptyList(), "UP" to emptyList(), "DOWN" to emptyList(), "RIGHT" to emptyList()),
            listOf("C" to listOf("CTRL"), "V" to listOf("CTRL"), "Z" to listOf("CTRL"), "TAB" to listOf("ALT"), "F4" to listOf("ALT"))
        )
        keyRows.forEach { row ->
            Row(
                modifier = Modifier.fillMaxWidth().horizontalScroll(rememberScrollState()),
                horizontalArrangement = Arrangement.spacedBy(6.dp)
            ) {
                row.forEach { (key, mods) ->
                    val label = if (mods.isEmpty()) key else "${mods.joinToString("+")}+$key"
                    OutlinedButton(
                        onClick = { sendAsync { client.sendInputKey(computer, key, mods) } },
                        contentPadding = PaddingValues(horizontal = 10.dp, vertical = 6.dp)
                    ) {
                        Text(label, style = MaterialTheme.typography.labelMedium)
                    }
                }
            }
        }
    }
}

@Composable
private fun MediaAndPowerTab(
    computer: RemoteComputer,
    capabilities: AgentCapabilities?,
    client: LocalAgentClient,
    onPowerCommand: (RemoteComputer, RemoteCommand) -> Unit,
    onMessage: (String) -> Unit
) {
    val scope = rememberCoroutineScope()

    fun sendMedia(cmd: MediaCommand) {
        scope.launch {
            try {
                val msg = withContext(Dispatchers.IO) { client.sendMedia(computer, cmd) }
                onMessage(msg)
            } catch (e: Exception) {
                onMessage(e.message ?: "Media command failed")
            }
        }
    }

    Column(
        modifier = Modifier.fillMaxSize().verticalScroll(rememberScrollState()),
        verticalArrangement = Arrangement.spacedBy(12.dp)
    ) {
        CapabilityWarningBanner(capabilities?.media, "Media & volume")

        Text("Volume", style = MaterialTheme.typography.titleSmall, fontWeight = FontWeight.SemiBold)
        Row(modifier = Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
            OutlinedButton(onClick = { sendMedia(MediaCommand.VolumeDown) }, modifier = Modifier.weight(1f)) { Text("Vol -") }
            OutlinedButton(onClick = { sendMedia(MediaCommand.VolumeMute) }, modifier = Modifier.weight(1f)) { Text("Mute") }
            OutlinedButton(onClick = { sendMedia(MediaCommand.VolumeUp) }, modifier = Modifier.weight(1f)) { Text("Vol +") }
        }

        Text("Playback", style = MaterialTheme.typography.titleSmall, fontWeight = FontWeight.SemiBold)
        Row(modifier = Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
            OutlinedButton(onClick = { sendMedia(MediaCommand.PreviousTrack) }, modifier = Modifier.weight(1f)) { Text("Prev") }
            Button(onClick = { sendMedia(MediaCommand.PlayPause) }, modifier = Modifier.weight(1f)) { Text("Play/Pause") }
            OutlinedButton(onClick = { sendMedia(MediaCommand.NextTrack) }, modifier = Modifier.weight(1f)) { Text("Next") }
        }
        Row(modifier = Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
            OutlinedButton(onClick = { sendMedia(MediaCommand.Stop) }, modifier = Modifier.weight(1f)) { Text("Stop") }
            OutlinedButton(onClick = { sendMedia(MediaCommand.BrightnessDown) }, modifier = Modifier.weight(1f)) { Text("Bright -") }
            OutlinedButton(onClick = { sendMedia(MediaCommand.BrightnessUp) }, modifier = Modifier.weight(1f)) { Text("Bright +") }
        }

        HorizontalDivider(modifier = Modifier.padding(vertical = 4.dp))
        Text("Power", style = MaterialTheme.typography.titleSmall, fontWeight = FontWeight.SemiBold)
        Row(modifier = Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
            OutlinedButton(onClick = { onPowerCommand(computer, RemoteCommand.Lock) }, modifier = Modifier.weight(1f)) { Text("Lock") }
            OutlinedButton(onClick = { onPowerCommand(computer, RemoteCommand.Sleep) }, modifier = Modifier.weight(1f)) { Text("Sleep") }
            OutlinedButton(
                onClick = { onPowerCommand(computer, RemoteCommand.WakeOnLan) },
                enabled = computer.macAddress != null && computer.broadcastAddress != null,
                modifier = Modifier.weight(1f)
            ) { Text("Wake") }
        }
        Row(modifier = Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
            OutlinedButton(onClick = { onPowerCommand(computer, RemoteCommand.Restart) }, modifier = Modifier.weight(1f)) { Text("Restart") }
            OutlinedButton(
                onClick = { onPowerCommand(computer, RemoteCommand.ShutDown) },
                colors = ButtonDefaults.outlinedButtonColors(contentColor = MaterialTheme.colorScheme.error),
                modifier = Modifier.weight(1f)
            ) { Text("Shut down") }
        }
    }
}

@Composable
private fun ScreenTab(
    computer: RemoteComputer,
    capabilities: AgentCapabilities?,
    client: LocalAgentClient,
    onMessage: (String) -> Unit
) {
    val scope = rememberCoroutineScope()
    var streaming by remember { mutableStateOf(true) }
    var quality by remember { mutableIntStateOf(55) }
    var frameBitmap by remember { mutableStateOf<ImageBitmap?>(null) }
    var frameRatio by remember { mutableStateOf(16f / 9f) }
    var viewSize by remember { mutableStateOf(IntSize.Zero) }
    var quickText by remember { mutableStateOf("") }

    suspend fun fetchOnce() {
        try {
            val frame = withContext(Dispatchers.IO) { client.captureScreen(computer, 1280, quality) }
            val decoded = withContext(Dispatchers.Default) {
                BitmapFactory.decodeByteArray(frame.jpegBytes, 0, frame.jpegBytes.size)?.asImageBitmap()
            }
            if (decoded != null) {
                frameBitmap = decoded
                if (frame.height > 0) {
                    frameRatio = frame.width.toFloat() / frame.height.toFloat()
                }
            }
        } catch (e: Exception) {
            onMessage(e.message ?: "Screen capture failed")
            streaming = false
        }
    }

    LaunchedEffect(computer.deviceId, streaming, quality) {
        if (!streaming) return@LaunchedEffect
        while (isActive && streaming) {
            fetchOnce()
            delay(450L)
        }
    }

    Column(
        modifier = Modifier.fillMaxSize().verticalScroll(rememberScrollState()),
        verticalArrangement = Arrangement.spacedBy(10.dp)
    ) {
        CapabilityWarningBanner(capabilities?.screen, "Live screen mirroring")

        Row(modifier = Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
            Button(onClick = { streaming = !streaming }) {
                Text(if (streaming) "Pause" else "Resume")
            }
            OutlinedButton(onClick = { scope.launch { fetchOnce() } }) {
                Text("Snapshot")
            }
            OutlinedButton(onClick = { quality = if (quality == 55) 80 else 55 }) {
                Text(if (quality == 55) "Quality: Fast" else "Quality: HD")
            }
        }

        Box(
            modifier = Modifier
                .fillMaxWidth()
                .aspectRatio(frameRatio.coerceIn(0.5f, 3.0f))
                .clip(RoundedCornerShape(12.dp))
                .background(Color.Black)
                .onSizeChanged { viewSize = it }
                .pointerInput(computer.deviceId) {
                    detectTapGestures(
                        onTap = { offset ->
                            if (viewSize.width > 0 && viewSize.height > 0) {
                                val nx = (offset.x / viewSize.width).toDouble().coerceIn(0.0, 1.0)
                                val ny = (offset.y / viewSize.height).toDouble().coerceIn(0.0, 1.0)
                                scope.launch {
                                    try {
                                        withContext(Dispatchers.IO) {
                                            client.sendInputAbsoluteClick(computer, nx, ny, "left", "click")
                                        }
                                    } catch (e: Exception) {
                                        onMessage(e.message ?: "Tap click failed")
                                    }
                                }
                            }
                        },
                        onLongPress = { offset ->
                            if (viewSize.width > 0 && viewSize.height > 0) {
                                val nx = (offset.x / viewSize.width).toDouble().coerceIn(0.0, 1.0)
                                val ny = (offset.y / viewSize.height).toDouble().coerceIn(0.0, 1.0)
                                scope.launch {
                                    try {
                                        withContext(Dispatchers.IO) {
                                            client.sendInputAbsoluteClick(computer, nx, ny, "right", "click")
                                        }
                                    } catch (e: Exception) {
                                        onMessage(e.message ?: "Right click failed")
                                    }
                                }
                            }
                        }
                    )
                },
            contentAlignment = Alignment.Center
        ) {
            if (frameBitmap != null) {
                Image(
                    bitmap = frameBitmap!!,
                    contentDescription = "PC Screen",
                    contentScale = ContentScale.Fit,
                    modifier = Modifier.fillMaxSize()
                )
            } else {
                Text("Waiting for screen frame...", color = Color.White, style = MaterialTheme.typography.bodySmall)
            }
        }

        Text(
            "Tap screen to left-click; long-press to right-click (requires Mouse & keyboard capability).",
            style = MaterialTheme.typography.bodySmall,
            color = MaterialTheme.colorScheme.onSurfaceVariant
        )

        Row(
            modifier = Modifier.fillMaxWidth(),
            verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.spacedBy(8.dp)
        ) {
            OutlinedTextField(
                value = quickText,
                onValueChange = { quickText = it },
                label = { Text("Quick type") },
                modifier = Modifier.weight(1f),
                singleLine = true
            )
            Button(onClick = {
                val t = quickText
                quickText = ""
                if (t.isNotEmpty()) {
                    scope.launch {
                        try {
                            withContext(Dispatchers.IO) { client.sendInputText(computer, t) }
                        } catch (e: Exception) {
                            onMessage(e.message ?: "Type failed")
                        }
                    }
                }
            }) { Text("Send") }
        }
    }
}

@Composable
private fun FilesTab(
    computer: RemoteComputer,
    capabilities: AgentCapabilities?,
    client: LocalAgentClient,
    onDownloadFile: (RemoteComputer, RemoteFileEntry) -> Unit,
    onRequestUpload: (RemoteComputer, String, () -> Unit) -> Unit,
    onMessage: (String) -> Unit
) {
    val scope = rememberCoroutineScope()
    var fileList by remember { mutableStateOf<RemoteFileList?>(null) }
    var loading by remember { mutableStateOf(false) }
    var showMkdir by remember { mutableStateOf(false) }
    var mkdirName by remember { mutableStateOf("") }
    var renameTarget by remember { mutableStateOf<RemoteFileEntry?>(null) }
    var renameName by remember { mutableStateOf("") }
    var deleteTarget by remember { mutableStateOf<RemoteFileEntry?>(null) }

    fun loadPath(path: String?) {
        scope.launch {
            loading = true
            try {
                fileList = withContext(Dispatchers.IO) { client.listFiles(computer, path) }
            } catch (e: Exception) {
                onMessage(e.message ?: "Failed to list files")
            } finally {
                loading = false
            }
        }
    }

    LaunchedEffect(computer.deviceId) {
        loadPath(null)
    }

    Column(modifier = Modifier.fillMaxSize()) {
        CapabilityWarningBanner(capabilities?.files, "File browser & transfers")

        val currentPath = fileList?.currentPath ?: ""
        Text(
            if (currentPath.isBlank()) "Drives" else currentPath,
            style = MaterialTheme.typography.titleSmall,
            fontWeight = FontWeight.SemiBold,
            maxLines = 2,
            overflow = TextOverflow.Ellipsis
        )
        Spacer(Modifier.height(6.dp))
        Row(
            modifier = Modifier.fillMaxWidth().horizontalScroll(rememberScrollState()),
            horizontalArrangement = Arrangement.spacedBy(8.dp)
        ) {
            OutlinedButton(
                onClick = { loadPath(fileList?.parentPath) },
                enabled = !loading && currentPath.isNotBlank()
            ) { Text("Up") }
            OutlinedButton(
                onClick = { loadPath(currentPath.ifBlank { null }) },
                enabled = !loading
            ) { Text("Refresh") }
            OutlinedButton(
                onClick = { onRequestUpload(computer, currentPath) { loadPath(currentPath) } },
                enabled = !loading && currentPath.isNotBlank()
            ) { Text("Upload") }
            OutlinedButton(
                onClick = {
                    mkdirName = ""
                    showMkdir = true
                },
                enabled = !loading && currentPath.isNotBlank()
            ) { Text("New Folder") }
        }
        Spacer(Modifier.height(8.dp))

        LazyColumn(
            modifier = Modifier.fillMaxSize(),
            verticalArrangement = Arrangement.spacedBy(6.dp)
        ) {
            items(fileList?.entries ?: emptyList(), key = { it.fullPath }) { entry ->
                Card(
                    modifier = Modifier
                        .fillMaxWidth()
                        .clickable {
                            if (entry.isDirectory) {
                                loadPath(entry.fullPath)
                            }
                        }
                ) {
                    Column(modifier = Modifier.padding(12.dp)) {
                        Text(
                            if (entry.isDirectory) "[DIR] ${entry.name}" else entry.name,
                            fontWeight = FontWeight.SemiBold,
                            maxLines = 1,
                            overflow = TextOverflow.Ellipsis
                        )
                        if (!entry.isDirectory) {
                            Text(
                                "${entry.sizeBytes} bytes",
                                style = MaterialTheme.typography.bodySmall,
                                color = MaterialTheme.colorScheme.onSurfaceVariant
                            )
                        }
                        Row(
                            modifier = Modifier.fillMaxWidth().horizontalScroll(rememberScrollState()),
                            horizontalArrangement = Arrangement.spacedBy(6.dp)
                        ) {
                            TextButton(onClick = {
                                scope.launch {
                                    try {
                                        val msg = withContext(Dispatchers.IO) { client.openFileOnPc(computer, entry.fullPath) }
                                        onMessage(msg)
                                    } catch (e: Exception) {
                                        onMessage(e.message ?: "Open failed")
                                    }
                                }
                            }) { Text("Open on PC") }

                            if (!entry.isDirectory) {
                                TextButton(onClick = { onDownloadFile(computer, entry) }) { Text("Download") }
                            }
                            if (currentPath.isNotBlank()) {
                                TextButton(onClick = {
                                    renameTarget = entry
                                    renameName = entry.name
                                }) { Text("Rename") }
                                TextButton(onClick = { deleteTarget = entry }) {
                                    Text("Delete", color = MaterialTheme.colorScheme.error)
                                }
                            }
                        }
                    }
                }
            }
        }
    }

    if (showMkdir) {
        AlertDialog(
            onDismissRequest = { showMkdir = false },
            title = { Text("Create folder") },
            text = {
                OutlinedTextField(
                    value = mkdirName,
                    onValueChange = { mkdirName = it },
                    label = { Text("Folder name") },
                    singleLine = true
                )
            },
            confirmButton = {
                Button(onClick = {
                    val parent = fileList?.currentPath ?: return@Button
                    val name = mkdirName.trim()
                    showMkdir = false
                    if (name.isNotEmpty()) {
                        scope.launch {
                            try {
                                val msg = withContext(Dispatchers.IO) { client.createDirectory(computer, parent, name) }
                                onMessage(msg)
                                loadPath(parent)
                            } catch (e: Exception) {
                                onMessage(e.message ?: "Create folder failed")
                            }
                        }
                    }
                }) { Text("Create") }
            },
            dismissButton = { TextButton(onClick = { showMkdir = false }) { Text("Cancel") } }
        )
    }

    renameTarget?.let { target ->
        AlertDialog(
            onDismissRequest = { renameTarget = null },
            title = { Text("Rename") },
            text = {
                OutlinedTextField(
                    value = renameName,
                    onValueChange = { renameName = it },
                    label = { Text("New name") },
                    singleLine = true
                )
            },
            confirmButton = {
                Button(onClick = {
                    val newName = renameName.trim()
                    renameTarget = null
                    if (newName.isNotEmpty()) {
                        scope.launch {
                            try {
                                val msg = withContext(Dispatchers.IO) { client.renameFile(computer, target.fullPath, newName) }
                                onMessage(msg)
                                loadPath(fileList?.currentPath)
                            } catch (e: Exception) {
                                onMessage(e.message ?: "Rename failed")
                            }
                        }
                    }
                }) { Text("Save") }
            },
            dismissButton = { TextButton(onClick = { renameTarget = null }) { Text("Cancel") } }
        )
    }

    deleteTarget?.let { target ->
        AlertDialog(
            onDismissRequest = { deleteTarget = null },
            title = { Text("Delete ${target.name}?") },
            text = { Text("This permanently deletes '${target.fullPath}' on the PC.") },
            confirmButton = {
                Button(
                    colors = ButtonDefaults.buttonColors(containerColor = MaterialTheme.colorScheme.error),
                    onClick = {
                        deleteTarget = null
                        scope.launch {
                            try {
                                val msg = withContext(Dispatchers.IO) { client.deleteFile(computer, target.fullPath) }
                                onMessage(msg)
                                loadPath(fileList?.currentPath)
                            } catch (e: Exception) {
                                onMessage(e.message ?: "Delete failed")
                            }
                        }
                    }
                ) { Text("Delete") }
            },
            dismissButton = { TextButton(onClick = { deleteTarget = null }) { Text("Cancel") } }
        )
    }
}

@Composable
private fun AppsAndTasksTab(
    computer: RemoteComputer,
    capabilities: AgentCapabilities?,
    client: LocalAgentClient,
    onMessage: (String) -> Unit
) {
    val scope = rememberCoroutineScope()
    var showProcesses by remember { mutableStateOf(false) }
    var apps by remember { mutableStateOf<List<RemoteAppShortcut>>(emptyList()) }
    var processes by remember { mutableStateOf<List<RemoteProcessInfo>>(emptyList()) }
    var filter by remember { mutableStateOf("") }
    var customTarget by remember { mutableStateOf("") }
    var killTarget by remember { mutableStateOf<RemoteProcessInfo?>(null) }

    fun refresh() {
        scope.launch {
            try {
                if (showProcesses) {
                    processes = withContext(Dispatchers.IO) { client.listProcesses(computer) }
                } else {
                    apps = withContext(Dispatchers.IO) { client.listApps(computer) }
                }
            } catch (e: Exception) {
                onMessage(e.message ?: "Failed to load")
            }
        }
    }

    LaunchedEffect(computer.deviceId, showProcesses) {
        refresh()
    }

    Column(modifier = Modifier.fillMaxSize()) {
        CapabilityWarningBanner(capabilities?.appsAndProcesses, "App launcher & Task Manager")

        Row(modifier = Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
            FilterChip(selected = !showProcesses, onClick = { showProcesses = false }, label = { Text("App Launcher") })
            FilterChip(selected = showProcesses, onClick = { showProcesses = true }, label = { Text("Task Manager") })
            Spacer(Modifier.weight(1f))
            TextButton(onClick = ::refresh) { Text("Refresh") }
        }

        if (!showProcesses) {
            Row(
                modifier = Modifier.fillMaxWidth().padding(vertical = 6.dp),
                verticalAlignment = Alignment.CenterVertically,
                horizontalArrangement = Arrangement.spacedBy(8.dp)
            ) {
                OutlinedTextField(
                    value = customTarget,
                    onValueChange = { customTarget = it },
                    label = { Text("Run app or URL") },
                    modifier = Modifier.weight(1f),
                    singleLine = true
                )
                Button(onClick = {
                    val target = customTarget.trim()
                    if (target.isNotEmpty()) {
                        scope.launch {
                            try {
                                val msg = withContext(Dispatchers.IO) { client.launchApp(computer, target) }
                                onMessage(msg)
                            } catch (e: Exception) {
                                onMessage(e.message ?: "Launch failed")
                            }
                        }
                    }
                }) { Text("Run") }
            }
        }

        OutlinedTextField(
            value = filter,
            onValueChange = { filter = it },
            label = { Text("Filter") },
            modifier = Modifier.fillMaxWidth().padding(bottom = 8.dp),
            singleLine = true
        )

        LazyColumn(modifier = Modifier.fillMaxSize(), verticalArrangement = Arrangement.spacedBy(6.dp)) {
            if (!showProcesses) {
                val filteredApps = apps.filter { filter.isBlank() || it.name.contains(filter, ignoreCase = true) }
                items(filteredApps, key = { it.name + it.target }) { app ->
                    Card(modifier = Modifier.fillMaxWidth()) {
                        Row(
                            modifier = Modifier.padding(12.dp),
                            verticalAlignment = Alignment.CenterVertically
                        ) {
                            Text(app.name, modifier = Modifier.weight(1f), fontWeight = FontWeight.Medium)
                            Button(onClick = {
                                scope.launch {
                                    try {
                                        val msg = withContext(Dispatchers.IO) { client.launchApp(computer, app.target) }
                                        onMessage(msg)
                                    } catch (e: Exception) {
                                        onMessage(e.message ?: "Launch failed")
                                    }
                                }
                            }) { Text("Launch") }
                        }
                    }
                }
            } else {
                val filteredProcs = processes.filter {
                    filter.isBlank() ||
                        it.name.contains(filter, ignoreCase = true) ||
                        it.windowTitle.contains(filter, ignoreCase = true)
                }
                items(filteredProcs, key = { it.pid }) { proc ->
                    Card(modifier = Modifier.fillMaxWidth()) {
                        Row(
                            modifier = Modifier.padding(12.dp),
                            verticalAlignment = Alignment.CenterVertically
                        ) {
                            Column(modifier = Modifier.weight(1f)) {
                                Text("${proc.name} (${proc.pid})", fontWeight = FontWeight.SemiBold)
                                if (proc.windowTitle.isNotBlank()) {
                                    Text(proc.windowTitle, style = MaterialTheme.typography.bodySmall, maxLines = 1, overflow = TextOverflow.Ellipsis)
                                }
                                Text("${proc.memoryMb} MB", style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
                            }
                            TextButton(onClick = { killTarget = proc }) {
                                Text("End", color = MaterialTheme.colorScheme.error)
                            }
                        }
                    }
                }
            }
        }
    }

    killTarget?.let { proc ->
        AlertDialog(
            onDismissRequest = { killTarget = null },
            title = { Text("End ${proc.name}?") },
            text = { Text("Terminate PID ${proc.pid} on the PC? Unsaved work in that app will be lost.") },
            confirmButton = {
                Button(
                    colors = ButtonDefaults.buttonColors(containerColor = MaterialTheme.colorScheme.error),
                    onClick = {
                        killTarget = null
                        scope.launch {
                            try {
                                val msg = withContext(Dispatchers.IO) { client.killProcess(computer, proc.pid) }
                                onMessage(msg)
                                refresh()
                            } catch (e: Exception) {
                                onMessage(e.message ?: "Failed to end process")
                            }
                        }
                    }
                ) { Text("End task") }
            },
            dismissButton = { TextButton(onClick = { killTarget = null }) { Text("Cancel") } }
        )
    }
}

@Composable
private fun TerminalTab(
    computer: RemoteComputer,
    capabilities: AgentCapabilities?,
    client: LocalAgentClient,
    onMessage: (String) -> Unit
) {
    val scope = rememberCoroutineScope()
    var commandInput by remember { mutableStateOf("") }
    var workingDir by remember { mutableStateOf("") }
    var running by remember { mutableStateOf(false) }
    val history = remember { mutableStateListOf<String>() }

    Column(modifier = Modifier.fillMaxSize(), verticalArrangement = Arrangement.spacedBy(8.dp)) {
        CapabilityWarningBanner(capabilities?.terminal, "Remote PowerShell terminal")

        Row(
            modifier = Modifier.fillMaxWidth(),
            verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.spacedBy(8.dp)
        ) {
            Text(
                if (workingDir.isBlank()) "PowerShell (default user profile)" else workingDir,
                style = MaterialTheme.typography.bodySmall,
                modifier = Modifier.weight(1f),
                maxLines = 1,
                overflow = TextOverflow.Ellipsis
            )
            TextButton(onClick = { history.clear() }) { Text("Clear") }
        }

        Box(
            modifier = Modifier
                .weight(1f)
                .fillMaxWidth()
                .clip(RoundedCornerShape(10.dp))
                .background(Color(0xFF121417))
                .padding(10.dp)
        ) {
            LazyColumn(modifier = Modifier.fillMaxSize()) {
                items(history) { line ->
                    Text(
                        line,
                        color = Color(0xFFE6EDF3),
                        fontFamily = FontFamily.Monospace,
                        style = MaterialTheme.typography.bodySmall
                    )
                    Spacer(Modifier.height(6.dp))
                }
            }
        }

        Row(
            modifier = Modifier.fillMaxWidth(),
            verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.spacedBy(8.dp)
        ) {
            OutlinedTextField(
                value = commandInput,
                onValueChange = { commandInput = it },
                label = { Text("PowerShell command") },
                modifier = Modifier.weight(1f),
                singleLine = true
            )
            Button(
                enabled = !running && commandInput.isNotBlank(),
                onClick = {
                    val cmd = commandInput.trim()
                    commandInput = ""
                    running = true
                    history.add("PS> $cmd")
                    scope.launch {
                        try {
                            val res = withContext(Dispatchers.IO) {
                                client.execTerminal(computer, cmd, workingDir.ifBlank { null })
                            }
                            if (res.workingDirectory.isNotBlank()) {
                                workingDir = res.workingDirectory
                            }
                            if (res.stdout.isNotBlank()) history.add(res.stdout.trimEnd())
                            if (res.stderr.isNotBlank()) history.add("[stderr]\n${res.stderr.trimEnd()}")
                            if (res.timedOut) history.add("[timed out after 15s]")
                            else history.add("[exit ${res.exitCode}]")
                        } catch (e: Exception) {
                            onMessage(e.message ?: "Command failed")
                            history.add("[error] ${e.message}")
                        } finally {
                            running = false
                        }
                    }
                }
            ) { Text(if (running) "..." else "Run") }
        }
    }
}
