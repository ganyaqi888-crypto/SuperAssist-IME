package com.kingzcheung.xime.settings

import android.app.job.JobInfo
import android.app.job.JobScheduler
import android.content.ComponentName
import android.content.Context
import android.content.SharedPreferences
import android.os.FileObserver
import android.util.AtomicFile
import com.kingzcheung.xime.webdav.WebDav
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import org.json.JSONObject
import java.io.File
import java.io.FileOutputStream
import java.security.MessageDigest
import java.util.UUID

/** Opt-in uploads only. No automatic import, and no foreground service/polling loop. */
object AutomaticSettingsBackup {
    internal const val CHANGE_JOB = 0x43594201
    internal const val PERIODIC_JOB = 0x43594202
    internal const val QUIET_MS = 15_000L
    private const val PERIOD_MS = 6 * 60 * 60 * 1000L

    data class Status(val enabled: Boolean = false, val pending: Boolean = false,
                      val lastSuccess: Long = 0, val error: String = "")
    private data class State(
        val deviceId: String = UUID.randomUUID().toString(), val remoteName: String = "",
        val enabled: Boolean = false, val pending: Boolean = false, val revision: Long = 0,
        val changedAt: Long = 0, val digest: String = "", val destination: String = "",
        val lastSuccess: Long = 0, val error: String = "",
    )
    private val lock = Any()
    private val uploadMutex = Mutex()
    private val liveScope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
    private val liveAttempt = SettingsBackupDebouncer(liveScope, QUIET_MS) {
        val context = synchronized(lock) { app } ?: return@SettingsBackupDebouncer
        perform(context)
        synchronized(lock) {
            // A change during export/upload gets one new quiet period. Network failures
            // stay with the persistent JobScheduler backoff instead of a busy retry loop.
            if (state.enabled && state.pending && state.error.isBlank()) liveAttemptAgain()
        }
    }
    private var app: Context? = null
    private var state = State()
    private var restoring = 0
    private var running = false
    private val listeners = mutableListOf<Pair<SharedPreferences, SharedPreferences.OnSharedPreferenceChangeListener>>()
    private val observers = mutableListOf<FileObserver>()
    private val mutableStatus = MutableStateFlow(Status())
    val status = mutableStatus.asStateFlow()

    fun initialize(context: Context) {
        synchronized(lock) {
            if (app != null) return
            app = context.applicationContext
            state = readState(context)
            publish()
            observePreferences(context, "kime_settings") { key ->
                key !in BackupManager.DEVICE_STATE_KEYS && !key.startsWith("device_")
            }
            BackupManager.SETTINGS_PREFS.forEach { observePreferences(context, it) { true } }
            BackupManager.PARTIAL_PREFS.forEach { (name, keys) -> observePreferences(context, name) { it in keys } }
            observePreferences(context, "market_installed_versions") { it.startsWith("model:") }
            observePreferences(context, PortableAssistant.STORE) { PortableAssistant.allowed(it, true, true) }
            // Saving/changing the cloud destination retries an outstanding backup; passwords are never exported.
            observePreferences(context, WebDav.PREFS) { true }
            observeSettingsFiles(context)
            if (state.enabled) {
                schedulePeriodic(context)
                state = state.copy(pending = true)
                save(context)
                if (scheduler(context).getPendingJob(CHANGE_JOB) == null) scheduleChange(context)
                liveAttempt.signal()
            }
        }
    }

    fun setEnabled(context: Context, enabled: Boolean) {
        initialize(context)
        synchronized(lock) {
            state = state.copy(enabled = enabled, pending = enabled, error = "")
            save(context)
            if (enabled) {
                schedulePeriodic(context)
                markChanged(context)
            } else {
                liveAttempt.cancelWaiting()
                scheduler(context).cancel(CHANGE_JOB)
                scheduler(context).cancel(PERIODIC_JOB)
            }
        }
    }

    fun retry(context: Context) = markChanged(context)

    private fun observePreferences(context: Context, name: String, accepts: (String) -> Boolean) {
        val prefs = context.getSharedPreferences(name, Context.MODE_PRIVATE)
        val listener = SharedPreferences.OnSharedPreferenceChangeListener { _, key ->
            if (key == null || accepts(key)) markChanged(context, notifySync = key == null || !SyncApplyPolicy.localOnly("$name/$key"))
        }
        prefs.registerOnSharedPreferenceChangeListener(listener)
        listeners += prefs to listener // SharedPreferences only retains listeners weakly.
    }

    @Suppress("DEPRECATION")
    private fun observeSettingsFiles(context: Context) {
        // Watch portable settings, not every keystroke's userdb WAL. Learning
        // databases remain part of the explicit complete backup only.
        val root = context.filesDir
        val folders = listOf(root, File(root, "rime"), File(root, "rime/themes"), File(root, BackupManager.CELLS_DIR))
        for (folder in folders.filter { it.isDirectory }) {
            val observer = object : FileObserver(folder.path, CLOSE_WRITE or MOVED_TO or DELETE or CREATE) {
                override fun onEvent(event: Int, path: String?) {
                    if (path == null) return
                    val relevant = when (folder) {
                        root -> BackupManager.isFilesEntry(path, false)
                        File(root, "rime") -> BackupManager.isRimeSettingsFile(path)
                        File(root, BackupManager.CELLS_DIR) -> BackupManager.isCellEntry(path)
                        else -> true
                    }
                    if (relevant) markChanged(context, notifySync = folder != File(root, "rime/themes") && !(folder == File(root, "rime") && path == "themes"))
                }
            }
            observer.startWatching(); observers += observer
        }
    }

    private fun markChanged(context: Context, notifySync: Boolean = true) {
        synchronized(lock) {
            if (notifySync && restoring == 0) SettingsSync.changed(context)
            if (!state.enabled || restoring > 0) return
            state = state.copy(pending = true, revision = state.revision + 1, changedAt = System.currentTimeMillis(), error = "")
            save(context)
            // Do not cancel a running HTTP upload or keep replacing an already queued job.
            if (!running && scheduler(context).getPendingJob(CHANGE_JOB) == null) scheduleChange(context)
            liveAttempt.signal()
        }
    }

    internal fun beginRestore() = synchronized(lock) { restoring++ }
    internal fun endRestore(context: Context, notifySync: Boolean = true) {
        synchronized(lock) { restoring = (restoring - 1).coerceAtLeast(0) }
        markChanged(context, notifySync)
    }

    private fun liveAttemptAgain() { liveAttempt.signal() }

    /** Called on an IO dispatcher by JobService; true means retry with system backoff. */
    internal suspend fun perform(context: Context): Boolean = uploadMutex.withLock {
        initialize(context)
        val initial = synchronized(lock) {
            if (!state.enabled) return@withLock false
            if (restoring > 0 || System.currentTimeMillis() - state.changedAt < QUIET_MS) return@withLock true
            running = true
            state
        }
        try {
            if (!com.kingzcheung.xime.cloud.CloudBackups.configured(context)) {
                synchronized(lock) { state = state.copy(pending = true, error = "请先选择并连接网盘"); save(context) }
                return@withLock false // Saving the connection wakes us; avoid a permanent retry loop without an account.
            }
            val destination = MessageDigest.getInstance("SHA-256")
                .digest(com.kingzcheung.xime.cloud.CloudBackups.destination(context).toByteArray())
                .joinToString("") { "%02x".format(it) }
            val vaultKey = ProfileVault.active(context)
            val raw = PersonalSettingsBackup.snapshot(context, privateProfile = vaultKey != null)
            val digest = ProfileVault.fingerprint(raw, vaultKey)
            val name = initial.remoteName.ifBlank {
                PersonalSettingsBackup.automaticName(PersonalSettingsBackup.deviceName(context), initial.deviceId)
            }
            synchronized(lock) {
                if (!state.enabled) return@withLock false
                if (restoring > 0 || state.revision != initial.revision) return@withLock true
            }
            if (digest != initial.digest || destination != initial.destination) {
                val bytes = if (vaultKey == null) raw else ProfileVault.seal(raw, vaultKey)
                PersonalSettingsBackup.uploadBytes(context, name, bytes, createOnly = false)
            }
            currentCoroutineContext().ensureActive()
            synchronized(lock) {
                if (!state.enabled) return@withLock false
                state = state.copy(remoteName = name, digest = digest, destination = destination,
                    pending = state.revision != initial.revision, error = "",
                    lastSuccess = if (digest != initial.digest || destination != initial.destination) System.currentTimeMillis() else state.lastSuccess)
                save(context)
                state.pending
            }
        } catch (e: Exception) {
            if (e is kotlinx.coroutines.CancellationException) throw e
            synchronized(lock) {
                if (!state.enabled) return@withLock false
                // Do not persist credentials, server URLs or raw response bodies in status text.
                state = state.copy(pending = true, error = "暂未备份成功，联网后自动重试")
                save(context)
            }
            true
        } finally {
            synchronized(lock) { running = false }
        }
    }

    /** Close the small completion race: a setting may change after the upload was marked clean. */
    internal fun finished(context: Context, rescheduled: Boolean) = synchronized(lock) {
        if (!rescheduled && state.enabled && state.pending && com.kingzcheung.xime.cloud.CloudBackups.configured(context)) scheduleChange(context)
    }

    private fun scheduler(context: Context) = context.getSystemService(JobScheduler::class.java)
    private fun base(context: Context, id: Int) = JobInfo.Builder(id, ComponentName(context, PersonalSettingsBackupJob::class.java))
        .setRequiredNetworkType(JobInfo.NETWORK_TYPE_ANY).setPersisted(true)
        .setBackoffCriteria(30_000L, JobInfo.BACKOFF_POLICY_EXPONENTIAL)
    private fun scheduleChange(context: Context) {
        val result = scheduler(context).schedule(base(context, CHANGE_JOB).setMinimumLatency(QUIET_MS).build())
        if (result == JobScheduler.RESULT_FAILURE) {
            state = state.copy(error = "系统暂未安排备份，重新打开输入法后重试"); save(context)
        }
    }
    private fun schedulePeriodic(context: Context) {
        if (scheduler(context).getPendingJob(PERIODIC_JOB) == null)
            scheduler(context).schedule(base(context, PERIODIC_JOB).setPeriodic(PERIOD_MS).build())
    }

    private fun file(context: Context) = AtomicFile(File(context.noBackupFilesDir, "automatic-settings-backup.json"))
    private fun publish() { mutableStatus.value = Status(state.enabled, state.pending, state.lastSuccess, state.error) }
    private fun save(context: Context) {
        val json = JSONObject().put("deviceId", state.deviceId).put("remoteName", state.remoteName)
            .put("enabled", state.enabled).put("pending", state.pending).put("revision", state.revision)
            .put("changedAt", state.changedAt).put("digest", state.digest).put("destination", state.destination)
            .put("lastSuccess", state.lastSuccess).put("error", state.error)
        val atomic = file(context)
        var stream: FileOutputStream? = null
        try {
            stream = atomic.startWrite()
            stream.write(json.toString().toByteArray(Charsets.UTF_8)); atomic.finishWrite(stream)
        } catch (_: Exception) {
            runCatching { atomic.failWrite(stream) }
            // A full disk must never break typing or changing an unrelated setting.
            state = state.copy(error = "备份状态暂未保存，请检查手机存储空间")
        }
        publish()
    }
    private fun readState(context: Context): State = runCatching {
        val json = JSONObject(file(context).readFully().toString(Charsets.UTF_8))
        State(json.getString("deviceId"), json.optString("remoteName"), json.optBoolean("enabled"),
            json.optBoolean("pending"), json.optLong("revision"), json.optLong("changedAt"),
            json.optString("digest"), json.optString("destination"), json.optLong("lastSuccess"), json.optString("error"))
    }.getOrDefault(State())
}
