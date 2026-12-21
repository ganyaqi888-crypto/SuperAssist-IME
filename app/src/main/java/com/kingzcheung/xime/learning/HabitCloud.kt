package com.kingzcheung.xime.learning

import android.Manifest
import android.content.Context
import android.content.pm.PackageManager
import android.os.SystemClock
import android.util.AtomicFile
import com.kingzcheung.xime.cloud.BaiduAccount
import com.kingzcheung.xime.cloud.BaiduCloudClient
import com.kingzcheung.xime.cloud.CloudProvider
import com.kingzcheung.xime.cloud.CloudSelection
import com.kingzcheung.xime.cloud.SyncCancellation
import com.kingzcheung.xime.cloud.readCloudBytes
import com.kingzcheung.xime.settings.IncognitoState
import kotlinx.coroutines.*
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import java.io.File
import java.io.FileNotFoundException
import java.security.MessageDigest
import java.util.UUID
import java.util.concurrent.atomic.AtomicBoolean
import java.util.concurrent.atomic.AtomicLong
import java.util.concurrent.atomic.AtomicReference

/** The transport is deliberately opaque to the data. SharedHabits validates the entire set. */
internal object HabitTransfer {
    const val FOLDER = "Habits-v1"
    const val LIMIT = 256 * 1024
    private const val MAX_DEVICES = 64
    private val ID = Regex("[0-9a-f]{32}")
    fun validId(id: String) = ID.matches(id)

    interface Remote {
        fun list(): List<BaiduCloudClient.Entry>
        fun get(entry: BaiduCloudClient.Entry): ByteArray
        fun put(path: String, body: ByteArray, createOnly: Boolean)
    }

    data class Result(val peers: Int, val uploaded: Boolean, val joined: Boolean)

    fun exchange(
        self: String, remote: Remote, guard: () -> Unit,
        applyPeers: (Map<String, ByteArray>) -> Boolean, outgoing: (HabitFormat.Counts?) -> ByteArray?
    ): Result {
        require(validId(self))
        guard()
        val listed = remote.list()
        guard()
        val files = sortedMapOf<String, BaiduCloudClient.Entry>()
        for (entry in listed) {
            if (!entry.name.endsWith(".json")) continue
            val id = entry.name.removeSuffix(".json")
            if (!validId(id)) continue
            require(entry.path == "/apps/${BaiduAccount.APP_NAME}/$FOLDER/${entry.name}")
            require(!entry.directory && entry.size in 1L..LIMIT.toLong())
            require(files.put(id, entry) == null && files.size <= MAX_DEVICES)
        }
        require(self in files || files.size < MAX_DEVICES)
        val peers = linkedMapOf<String, ByteArray>()
        var previous: ByteArray? = null
        var own: HabitFormat.Counts? = null
        for ((id, entry) in files) {
            guard()
            val bytes = remote.get(entry)
            guard()
            require(bytes.size.toLong() == entry.size)
            if (id == self) {
                own = HabitFormat.decode(self, bytes) // Never replace an invalid or mismatched owner.
                previous = bytes
            } else peers[id] = bytes
        }
        guard()
        check(applyPeers(peers))
        guard()
        val bytes = checkNotNull(outgoing(own))
        require(bytes.size in 1..LIMIT)
        // Only the canonical numeric model can leave this process, even on caller error.
        val body = HabitFormat.encode(self, HabitFormat.decode(self, bytes))
        require(body.size in 1..LIMIT)
        guard()
        val changed = !body.contentEquals(previous)
        if (changed) {
            remote.put("$FOLDER/$self.json", body, previous == null)
            guard()
        }
        return Result(peers.size, changed, previous == null)
    }
}

private class HabitBaidu(private val context: Context, private val client: BaiduCloudClient,
                         private val folder: String = HabitTransfer.FOLDER) :
    HabitTransfer.Remote {
    override fun list() = client.list(folder)
    override fun get(entry: BaiduCloudClient.Entry) =
        client.download(entry) { it.readCloudBytes(entry.size.toInt()) }

    override fun put(path: String, body: ByteArray, createOnly: Boolean) {
        // Only one transfer can run in this process. Replace any abandoned temporary file.
        val temporary = File(context.cacheDir, if (folder == HabitTransfer.FOLDER) "habit-upload.part" else "phrases-upload.part")
        try {
            temporary.writeBytes(body)
            client.put(path, temporary, createOnly)
        } finally {
            temporary.delete()
        }
    }
}

/** Elapsed time only throttles requests. Neither the clock nor server mtime ranks data. */
internal object HabitTiming {
    const val EDIT_MS = 12_000L
    const val FOLLOW_UP_MS = 48_000L
    const val MIN_INTERVAL = 30_000L
    fun retry(failures: Int) = MIN_INTERVAL * (1L shl (failures - 1).coerceIn(0, 5))
    fun waitMillis(now: Long, last: Long, failures: Int, interval: Long): Long {
        if (last < 0 || now < last || interval == 0L) return 0
        val gap = if (failures > 0) retry(failures) else interval
        return (gap - (now - last)).coerceAtLeast(0L)
    }
}

/** Requests made while throttled must survive until a successful pass covers that revision. */
internal class HabitRevisions {
    private val requested = AtomicLong()
    private var published = 0L // published is read and written only under the sync mutex
    fun request() { requested.incrementAndGet() }
    fun current() = requested.get()
    fun pending() = current() != published
    fun complete(revision: Long) { published = revision }
}

object HabitCloud {
    private val scope = CoroutineScope(Dispatchers.IO + SupervisorJob())
    private val serial = Mutex()
    private val active = AtomicReference<Job?>()
    private val generation = AtomicLong()
    private val changes = HabitRevisions()
    private val editing = AtomicBoolean()
    private val refreshing = AtomicBoolean()
    @Volatile private var app: Context? = null
    private val text = MutableStateFlow("等待检查百度网盘")
    val status: StateFlow<String> = text.asStateFlow()

    private data class Counts(
        val state: String = "idle", val runs: Int = 0, val peers: Int = 0,
        val uploads: Int = 0, val failures: Int = 0
    )
    @Volatile private var counts = Counts()
    fun diagnostics(): String = counts.run {
        "state=$state runs=$runs peers=$peers uploads=$uploads failures=$failures"
    }

    private enum class Trigger(val interval: Long) {
        CONNECT(0), MANUAL(5_000), START(HabitTiming.MIN_INTERVAL),
        EDIT(HabitTiming.MIN_INTERVAL), RETRY(HabitTiming.MIN_INTERVAL),
        REFRESH(120_000), PERIODIC(120_000), FOLLOW_UP(HabitTiming.MIN_INTERVAL)
    }

    fun start(context: Context) {
        val c = context.applicationContext
        app = c
        submit(c, Trigger.START)
    }

    /** IME focus changes never wait for disk, preferences or network. */
    fun refresh(context: Context) {
        val c = context.applicationContext
        app = c
        if (!refreshing.compareAndSet(false, true)) return
        val stamp = generation.get()
        scope.launch {
            try {
                attempt(c, Trigger.REFRESH, stamp)
                delay(15_000)
            } finally {
                refreshing.set(false)
            }
        }
    }

    fun changed() {
        val c = app ?: return
        changes.request()
        if (!editing.compareAndSet(false, true)) return
        val stamp = generation.get()
        scope.launch {
            try {
                if (stamp != generation.get() || runCatching { account(c) }.getOrNull() == null) return@launch
                HabitSyncJob.schedule(c, 45_000L)
                delay(HabitTiming.EDIT_MS)
            } finally {
                editing.set(false)
            }
            attempt(c, Trigger.EDIT, stamp)
        }
    }

    /** Called after explicit provider changes or successful authorization. */
    internal fun accountChanged(context: Context) {
        PhraseSharing.reset(context)
        reset(context, Trigger.CONNECT)
    }
    /** Also called immediately after toggling the opt-out. */
    fun syncNow(context: Context) = reset(context, Trigger.MANUAL)

    private fun reset(context: Context, reason: Trigger) {
        val c = context.applicationContext
        app = c
        val stamp = generation.incrementAndGet()
        active.get()?.cancel()
        if (reason == Trigger.CONNECT) counts = Counts()
        if (reason == Trigger.MANUAL) changes.request()
        submit(c, reason, stamp)
    }

    private fun submit(c: Context, reason: Trigger, stamp: Long = generation.get()) {
        scope.launch { attempt(c, reason, stamp) }
    }

    internal suspend fun background(c: Context, periodic: Boolean): Boolean =
        attempt(c, if (periodic) Trigger.PERIODIC else Trigger.RETRY, generation.get())

    private fun account(c: Context): String? {
        if (CloudSelection.selected(c) != CloudProvider.BAIDU || !BaiduAccount.configured(c)) return null
        if (c.checkSelfPermission(Manifest.permission.INTERNET) != PackageManager.PERMISSION_GRANTED) return null
        if (!SharedHabits.enabled(c)) return null
        return BaiduAccount.identity(c)
    }

    /** Stable per installation and account. Never included in Android data transfer or backup. */
    @Synchronized fun deviceId(context: Context, account: String): String {
        require(account.matches(Regex("[0-9]{1,64}")))
        val hash = MessageDigest.getInstance("SHA-256").digest(account.toByteArray(Charsets.UTF_8))
            .joinToString("") { "%02x".format(it) }
        val file = AtomicFile(File(context.noBackupFilesDir, "habit-device-$hash"))
        try {
            return file.openRead().use { stream ->
                val value = stream.readCloudBytes(32).toString(Charsets.US_ASCII)
                require(HabitTransfer.validId(value))
                value
            }
        } catch (missing: FileNotFoundException) {
            if (file.baseFile.exists()) throw missing
        }
        val value = UUID.randomUUID().toString().replace("-", "")
        val stream = file.startWrite()
        try {
            stream.write(value.toByteArray(Charsets.US_ASCII))
            file.finishWrite(stream)
        } catch (e: Exception) {
            file.failWrite(stream)
            throw e
        }
        check(file.openRead().use { it.readCloudBytes(32).toString(Charsets.US_ASCII) } == value)
        return value
    }

    /** A running retry belongs to JobScheduler. All other callers arm one persisted retry. */
    private suspend fun attempt(c: Context, reason: Trigger, stamp: Long): Boolean = serial.withLock {
        if (stamp != generation.get()) return@withLock false
        val expected = runCatching { account(c) }.getOrNull()
        if (expected == null) {
            HabitSyncJob.stop(c)
            counts = Counts("off")
            text.value = if (runCatching {
                CloudSelection.selected(c) == CloudProvider.BAIDU && BaiduAccount.configured(c)
            }.getOrDefault(false))
                "共享学习已关闭" else "未连接百度网盘，仅在本机学习"
            return@withLock false
        }
        HabitSyncJob.schedule(c)
        fun retry(after: Long): Boolean {
            if (reason == Trigger.RETRY) return true
            HabitSyncJob.schedule(c, after)
            return false
        }
        if ((reason == Trigger.EDIT || reason == Trigger.RETRY) &&
            counts.state == "ok" && !changes.pending()) return@withLock false
        val privacyStamp = IncognitoState.lastPrivacyChangeAt
        fun paused() = IncognitoState.active || IncognitoState.lastPrivacyChangeAt != privacyStamp ||
            SensitiveLearning.contextBlocked()
        fun pause(): Boolean {
            counts = counts.copy(state = "paused")
            text.value = "共享学习已暂时暂停"
            return retry(60_000L)
        }
        if (paused()) return@withLock pause()
        val prefs = c.getSharedPreferences(CloudSelection.PREFS, 0)
        var fails = 0
        var id = ""
        try {
            id = deviceId(c, expected)
            val last = prefs.getLong("habit_attempt_$id", -1L)
            fails = prefs.getInt("habit_failures_$id", 0).coerceIn(0, 6)
            val now = SystemClock.elapsedRealtime()
            val wait = HabitTiming.waitMillis(now, last, fails, reason.interval)
            if (wait > 0L) {
                if (counts.state == "idle") {
                    counts = Counts("waiting")
                    text.value = "等待下次同步"
                }
                if (fails > 0 || changes.pending() || reason == Trigger.START ||
                    reason == Trigger.MANUAL) return@withLock retry(wait)
                return@withLock false
            }
            if (stamp != generation.get()) return@withLock false
            val revision = changes.current()
            counts = counts.copy(state = "syncing")
            text.value = "正在同步学习偏好"
            prefs.edit().putLong("habit_attempt_$id", now).apply()
            var phraseState = ""
            var retryPhrases = false
            val result = withTimeout(120_000L) {
                withContext(SyncCancellation()) {
                    val running = checkNotNull(currentCoroutineContext()[Job])
                    active.set(running)
                    try {
                        val guard = {
                            running.ensureActive()
                            check(stamp == generation.get() && !paused() && account(c) == expected)
                        }
                        guard()
                        val remote = HabitBaidu(c, BaiduAccount.client(c, expected, guard))
                        val single = HabitTransfer.exchange(id, remote, guard,
                            { SharedHabits.applyRemote(c, expected, it) },
                            { own -> SharedHabits.outgoing(c, expected, own) })
                        if (PhraseSharing.opted(c)) {
                            guard()
                            val optedGuard = { guard(); check(PhraseSharing.opted(c)) }
                            phraseState = try {
                                val phrases = HabitBaidu(c, BaiduAccount.client(c,expected,optedGuard),PhraseBook.FOLDER)
                                PhraseSharing.exchange(c,expected,id,phrases,optedGuard)
                                " · 词组已同步"
                            } catch (e: Exception) {
                                currentCoroutineContext().ensureActive()
                                retryPhrases = true
                                " · 词组待重试"
                            }
                        }
                        single
                    } finally {
                        active.compareAndSet(running, null)
                    }
                }
            }
            if (stamp != generation.get() || account(c) != expected) return@withLock false
            if (retryPhrases && PhraseSharing.opted(c)) {
                if (paused()) return@withLock pause()
                fails = (fails + 1).coerceAtMost(6)
                prefs.edit().putLong("habit_attempt_$id",SystemClock.elapsedRealtime())
                    .putInt("habit_failures_$id",fails).apply()
                counts = counts.copy(state="retry",runs=counts.runs+1,peers=result.peers,
                    uploads=counts.uploads+if (result.uploaded) 1 else 0,failures=counts.failures+1)
                text.value = "单键偏好已同步，常用词组稍后自动重试"
                return@withLock retry(HabitTiming.retry(fails))
            }
            changes.complete(revision)
            prefs.edit().remove("habit_failures_$id").apply()
            counts = counts.copy(state = "ok", runs = counts.runs + 1, peers = result.peers,
                uploads = counts.uploads + if (result.uploaded) 1 else 0)
            text.value = (if (result.peers == 0) "已同步，等待其他设备加入"
                else "已同步其他 ${result.peers} 台设备的学习偏好") + phraseState
            if (reason == Trigger.CONNECT || result.joined) {
                scope.launch {
                    delay(HabitTiming.FOLLOW_UP_MS)
                    attempt(c, Trigger.FOLLOW_UP, stamp)
                }
            }
            if (changes.pending()) return@withLock retry(HabitTiming.MIN_INTERVAL)
            false
        } catch (_: Exception) {
            currentCoroutineContext().ensureActive()
            if (stamp != generation.get()) return@withLock false
            if (runCatching { account(c) }.getOrNull() != expected) {
                counts = Counts("off")
                text.value = "同步已暂停，请检查百度网盘授权"
                HabitSyncJob.stop(c)
                return@withLock false
            }
            if (paused()) return@withLock pause()
            fails = (fails + 1).coerceAtMost(6)
            if (id.isNotEmpty()) prefs.edit()
                .putLong("habit_attempt_$id", SystemClock.elapsedRealtime())
                .putInt("habit_failures_$id", fails).apply()
            counts = counts.copy(state = "retry", failures = counts.failures + 1)
            text.value = "同步未完成，本机学习记录已保留，稍后自动重试"
            retry(HabitTiming.retry(fails))
        }
    }
}
