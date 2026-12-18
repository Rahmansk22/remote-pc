package com.remotepc.control.data

data class RemoteComputer(
    val deviceId: String,
    val computerName: String,
    val host: String,
    val port: Int,
    val certificateSha256: String,
    val keyBase64: String,
    val addedAtMillis: Long,
    val macAddress: String? = null,
    val broadcastAddress: String? = null,
    val displayName: String? = null
)

data class PairingQr(
    val version: Int,
    val computerName: String,
    val host: String,
    val port: Int,
    val certificateSha256: String,
    val pairingToken: String,
    val expiresAtUnixSeconds: Long
)

data class AgentCapabilities(
    val input: Boolean,
    val media: Boolean,
    val files: Boolean,
    val screen: Boolean,
    val appsAndProcesses: Boolean,
    val terminal: Boolean
)

data class RemoteStatus(
    val computerName: String,
    val windowsVersion: String,
    val batteryPercent: Int?,
    val capturedAt: String,
    val macAddress: String?,
    val broadcastAddress: String?,
    val capabilities: AgentCapabilities? = null
)

data class RemoteActivityEntry(
    val timestamp: String,
    val operation: String,
    val outcome: String
)

enum class RemoteCommand(val wireName: String, val requiresConfirmation: Boolean = false) {
    Lock("LOCK_PC"),
    Sleep("SLEEP_PC", requiresConfirmation = true),
    ShutDown("SHUTDOWN_PC", requiresConfirmation = true),
    Restart("RESTART_PC", requiresConfirmation = true),
    WakeOnLan("WAKE_PC")
}

enum class MediaCommand(val wireName: String) {
    VolumeUp("VOLUME_UP"),
    VolumeDown("VOLUME_DOWN"),
    VolumeMute("VOLUME_MUTE"),
    PlayPause("MEDIA_PLAY_PAUSE"),
    NextTrack("MEDIA_NEXT"),
    PreviousTrack("MEDIA_PREV"),
    Stop("MEDIA_STOP"),
    BrightnessUp("BRIGHTNESS_UP"),
    BrightnessDown("BRIGHTNESS_DOWN")
}

data class RemoteFileEntry(
    val name: String,
    val fullPath: String,
    val isDirectory: Boolean,
    val sizeBytes: Long,
    val lastModifiedUtc: String
)

data class RemoteFileList(
    val currentPath: String,
    val parentPath: String?,
    val entries: List<RemoteFileEntry>
)

data class ScreenFrameResult(
    val jpegBytes: ByteArray,
    val width: Int,
    val height: Int
)

data class RemoteAppShortcut(
    val name: String,
    val target: String
)

data class RemoteProcessInfo(
    val pid: Int,
    val name: String,
    val windowTitle: String,
    val memoryMb: Double
)

data class TerminalResult(
    val exitCode: Int,
    val stdout: String,
    val stderr: String,
    val timedOut: Boolean,
    val workingDirectory: String
)
