package com.remotepc.control.background

import android.content.Context
import androidx.work.BackoffPolicy
import androidx.work.Constraints
import androidx.work.CoroutineWorker
import androidx.work.ExistingPeriodicWorkPolicy
import androidx.work.NetworkType
import androidx.work.PeriodicWorkRequestBuilder
import androidx.work.WorkManager
import androidx.work.WorkerParameters
import com.remotepc.control.data.DeviceCredentialStore
import com.remotepc.control.network.LocalAgentClient
import com.remotepc.control.network.MdnsDiscovery
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import java.util.concurrent.TimeUnit

object StatusHeartbeat {
    private const val UNIQUE_WORK_NAME = "remote_pc_status_heartbeat"

    fun schedule(context: Context) {
        val constraints = Constraints.Builder()
            .setRequiredNetworkType(NetworkType.CONNECTED)
            .build()
        val request = PeriodicWorkRequestBuilder<StatusHeartbeatWorker>(15, TimeUnit.MINUTES)
            .setConstraints(constraints)
            .setBackoffCriteria(BackoffPolicy.EXPONENTIAL, 30, TimeUnit.SECONDS)
            .build()

        WorkManager.getInstance(context.applicationContext)
            .enqueueUniquePeriodicWork(
                UNIQUE_WORK_NAME,
                ExistingPeriodicWorkPolicy.KEEP,
                request
            )
    }

    fun cancel(context: Context) {
        WorkManager.getInstance(context.applicationContext)
            .cancelUniqueWork(UNIQUE_WORK_NAME)
    }
}

/**
 * Refreshes saved computer metadata and connectivity while the app is closed.
 * It also asks mDNS for the laptop's current private address, so a saved
 * computer can be reached after DHCP assigns a different IPv4 address.
 */
class StatusHeartbeatWorker(
    context: Context,
    parameters: WorkerParameters
) : CoroutineWorker(context, parameters) {
    override suspend fun doWork(): Result {
        val devices = try {
            withContext(Dispatchers.IO) { DeviceCredentialStore(applicationContext).load() }
        } catch (exception: CancellationException) {
            throw exception
        } catch (_: Exception) {
            return Result.success()
        }

        if (devices.isEmpty()) {
            HeartbeatStore(applicationContext).record(System.currentTimeMillis(), emptySet())
            return Result.success()
        }

        val discovered = try {
            withContext(Dispatchers.IO) {
                MdnsDiscovery(applicationContext).discover()
            }
        } catch (exception: CancellationException) {
            throw exception
        } catch (_: Exception) {
            emptyList()
        }

        val currentDevices = MdnsDiscovery.resolveSavedComputers(devices, discovered)
        if (currentDevices != devices) {
            try {
                withContext(Dispatchers.IO) {
                    DeviceCredentialStore(applicationContext).save(currentDevices)
                }
            } catch (exception: CancellationException) {
                throw exception
            } catch (_: Exception) {
                // Keep the in-memory address for this run; the next run can retry.
            }
        }

        val client = LocalAgentClient()
        val onlineDeviceIds = currentDevices
            .mapNotNull { computer ->
                try {
                    withContext(Dispatchers.IO) { client.getStatus(computer) }
                    computer.deviceId
                } catch (exception: CancellationException) {
                    throw exception
                } catch (_: Exception) {
                    null
                }
            }
            .toSet()

        HeartbeatStore(applicationContext).record(System.currentTimeMillis(), onlineDeviceIds)
        return Result.success()
    }
}
