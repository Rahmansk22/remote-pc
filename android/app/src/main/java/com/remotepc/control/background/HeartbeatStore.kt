package com.remotepc.control.background

import android.content.Context

/**
 * Stores non-secret background check metadata. Paired-device credentials stay
 * in the Keystore-backed DeviceCredentialStore.
 */
class HeartbeatStore(context: Context) {
    private val preferences = context.applicationContext.getSharedPreferences(
        PREFERENCES_NAME,
        Context.MODE_PRIVATE
    )

    fun record(lastCheckMillis: Long, onlineDeviceIds: Set<String>) {
        preferences.edit()
            .putLong(KEY_LAST_CHECK, lastCheckMillis)
            .putStringSet(KEY_ONLINE_DEVICES, onlineDeviceIds)
            .apply()
    }

    fun lastCheckMillis(): Long = preferences.getLong(KEY_LAST_CHECK, 0L)

    fun onlineDeviceIds(): Set<String> =
        preferences.getStringSet(KEY_ONLINE_DEVICES, emptySet()) ?: emptySet()

    private companion object {
        const val PREFERENCES_NAME = "remote_pc_heartbeat"
        const val KEY_LAST_CHECK = "last_check_millis"
        const val KEY_ONLINE_DEVICES = "online_device_ids"
    }
}
