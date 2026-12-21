package com.kingzcheung.xime.learning

import android.content.Context
import android.util.AtomicFile
import com.kingzcheung.xime.cloud.BaiduAccount
import com.kingzcheung.xime.cloud.CloudProvider
import com.kingzcheung.xime.cloud.CloudSelection
import com.kingzcheung.xime.cloud.readCloudBytes
import com.kingzcheung.xime.settings.IncognitoState
import java.io.File
import java.io.FileNotFoundException
import java.security.MessageDigest
import java.util.concurrent.Executors
import java.util.concurrent.ExecutorService
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicLong

/** All reads must see already queued saves, including across rapid consent changes.
 * The blocking barrier is only used from the IO sync worker, never from the keyboard. */
internal class PhraseDisk(private val queue: ExecutorService) {
    fun execute(task: () -> Unit) { queue.execute(task) }
    fun readAfterWrites(task: () -> Unit) {
        queue.submit { task() }.get(20, TimeUnit.SECONDS)
    }
}

internal object PhraseSharing {
    private const val KEY = "shared_phrase_device_v1"
    private val epoch = AtomicLong()
    private val disk = PhraseDisk(Executors.newSingleThreadExecutor { task ->
        Thread(task, "ime-approved-phrases").apply { isDaemon = true }
    })
    // Serialize enqueueing edits with detaching their state. Never hold this lock over disk IO.
    private val admission = Any()
    private class State(val context: Context, val account: String, val id: String, val table: PhraseBook,
                        val data: PhraseBallot, val file: AtomicFile, val generation: Long) {
        val consent = binding(account)
        @Volatile var saved: PhraseBallot.Saved? = null
        @Volatile var failed = false
    }
    @Volatile private var state: State? = null
    private fun prefs(c: Context) = c.getSharedPreferences(CloudSelection.PREFS, 0)
    private fun binding(account: String) = MessageDigest.getInstance("SHA-256").digest(("Phrases-v1/"+account).toByteArray())
        .joinToString("") { "%02x".format(it) }
    fun connected(c: Context): Boolean = CloudSelection.selected(c) == CloudProvider.BAIDU &&
        BaiduAccount.configured(c) && SharedHabits.enabled(c)
    fun opted(c: Context): Boolean {
        val key = prefs(c).getString(KEY,null) ?: return false
        return runCatching { key == binding(BaiduAccount.identity(c)) }.getOrDefault(false)
    }
    fun toggle(c: Context, enabled: Boolean): Boolean {
        val value = if (enabled) {
            if (!connected(c)) return false
            binding(BaiduAccount.identity(c))
        } else null
        // This setting is independent of existing single-key consent.
        prefs(c).edit().putString(KEY,value).apply()
        reset(c)
        HabitCloud.syncNow(c)
        return true
    }
    fun reset(c: Context) {
        val app = c.applicationContext
        val generation = synchronized(admission) {
            state = null
            epoch.incrementAndGet()
        }
        if (!prefs(app).contains(KEY)) return
        disk.execute { runCatching {
            if (generation == epoch.get() && opted(app) && connected(app)) {
                val account = BaiduAccount.identity(app)
                load(app,account,HabitCloud.deviceId(app,account),generation)
            }
        } }
    }
    private fun load(c: Context, account: String, id: String, generation: Long) {
        if (!opted(c) || !connected(c) || generation != epoch.get() || BaiduAccount.identity(c) != account) return
        if (state?.id == id && state?.account == account && state?.generation == generation) return
        val table = PhraseBook(c.assets.open(PhraseBook.ASSET).use { it.readBytes() })
        val data = PhraseBallot(table)
        val file = AtomicFile(File(c.noBackupFilesDir, "approved-phrases-$id"))
        val fresh = State(c.applicationContext,account,id,table,data,file,generation)
        try {
            val raw = file.openRead().use { it.readCloudBytes(PhraseBook.MAX*3+2) }
            data.restore(id,raw)
            fresh.saved = data.snapshot(id)
        } catch (e: FileNotFoundException) { if (file.baseFile.exists()) throw e }
        if (opted(c) && connected(c) && BaiduAccount.identity(c) == account) synchronized(admission) {
            if (epoch.get() == generation) state = fresh
        }
    }
    private fun visible(): State? {
        val s = state ?: return null
        if (s.generation != epoch.get() || IncognitoState.active || SensitiveLearning.contextBlocked()) return null
        val c = s.context
        if (prefs(c).getString(KEY,null) != s.consent || !prefs(c).getBoolean("shared_habits_v1",true) ||
            CloudSelection.selected(c) != CloudProvider.BAIDU || !BaiduAccount.configured(c) ||
            runCatching { BaiduAccount.identity(c) }.getOrNull()!=s.account) return null
        return s
    }
    fun active() = state != null
    fun approved(code: String, word: String): Boolean =
        visible()?.table?.id(code,word)!=null && !SensitiveLearning.blocked(word)
    fun preferred(code: String): String? = visible()?.data?.preferred(code,System.currentTimeMillis())
        ?.takeUnless { SensitiveLearning.blocked(it) }

    private fun persist(s: State) {
        disk.execute {
            runCatching {
                val snapshot = s.data.snapshot(s.id)
                val stream = s.file.startWrite()
                try {
                    stream.write(snapshot.disk)
                    s.file.finishWrite(stream)
                } catch (e: Exception) { s.file.failWrite(stream); throw e }
                s.saved = snapshot
                s.failed = false
                if (s === state) HabitCloud.changed()
            }.onFailure { s.failed = true }
        }
    }
    fun edit(code: String, word: String, forget: Boolean): (() -> Unit)? {
        if (SensitiveLearning.blocked(word)) return null
        val s = visible() ?: return null
        val undo = synchronized(admission) {
            if (s !== state) return null
            val action = s.data.edit(code,word,forget,System.currentTimeMillis()) ?: return null
            persist(s)
            action
        }
        return { synchronized(admission) { if (s === state && undo()) persist(s) } }
    }
    internal fun exchange(c: Context, account: String, id: String, remote: HabitTransfer.Remote, guard: () -> Unit) {
        val generation = epoch.get()
        guard()
        disk.readAfterWrites { load(c,account,id,generation) }
        guard()
        val s = checkNotNull(state)
        val verify = {
            guard()
            check(s === state && s.id==id && s.account==account && !s.failed &&
                s.generation==epoch.get() && opted(c) && connected(c) && BaiduAccount.identity(c)==account)
        }
        val saved=s.saved
        val peers = PhraseTransfer.run(s.table,id,remote,verify,
            { saved?.outgoing ?: s.table.packet(id,emptyList()) }, { saved!=null }, { saved?.withdrawn.orEmpty() })
        verify()
        s.data.apply(peers,System.currentTimeMillis())
    }
}

internal object PhraseTransfer {
    fun run(book: PhraseBook, self: String, remote: HabitTransfer.Remote, guard: () -> Unit,
            local: () -> ByteArray, persisted: () -> Boolean, withdrawn: () -> Set<Int> = {emptySet()}): List<List<Int>> {
        require(HabitTransfer.validId(self))
        guard()
        val files = remote.list()
        guard()
        val visited = mutableSetOf<String>()
        val peers = mutableListOf<List<Int>>()
        var previous: ByteArray? = null
        for (entry in files) {
            if (!entry.name.endsWith(".json")) continue
            val id = entry.name.removeSuffix(".json")
            if (!HabitTransfer.validId(id)) continue
            require(visited.add(id) && visited.size<=64)
            require(entry.path=="/apps/"+BaiduAccount.APP_NAME+"/"+PhraseBook.FOLDER+"/"+entry.name &&
                !entry.directory && entry.size in 1L..PhraseBook.MAX.toLong())
            guard()
            val raw = remote.get(entry)
            guard()
            require(raw.size.toLong()==entry.size)
            val choices = book.parse(id,raw)
            if (id == self) previous = raw else peers.add(choices)
        }
        require(self in visited || visited.size < 64)
        guard()
        // All rows (including our own) have been validated. A missing local file must
        // neither rewrite a former ballot nor block us from reading other devices.
        if (previous != null && !persisted()) return peers
        val latest = book.parse(self,local())
        val votes = latest.associateByTo(mutableMapOf(),book::spelling)
        // Each ballot has one choice per spelling. Multiple changes can happen offline,
        // so the withdrawn ID may differ from the last published ID for this spelling.
        val removed = withdrawn().mapTo(hashSetOf(),book::spelling)
        if (previous!=null) {
            for (i in book.parse(self,previous)) {
                val code = book.spelling(i)
                if (code !in removed) votes.putIfAbsent(code,i)
            }
        }
        val outgoing = book.packet(self,votes.values)
        guard()
        if (!outgoing.contentEquals(previous)) {
            remote.put(PhraseBook.FOLDER+"/$self.json",outgoing,previous==null)
            guard()
        }
        return peers
    }
}
