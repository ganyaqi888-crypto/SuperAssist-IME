package com.kingzcheung.xime.learning

import android.content.Context
import com.kingzcheung.xime.association.AssociationManager
import com.kingzcheung.xime.association.PersonalContinuation
import com.kingzcheung.xime.cloud.BaiduAccount
import com.kingzcheung.xime.cloud.CloudProvider
import com.kingzcheung.xime.cloud.CloudSelection
import com.kingzcheung.xime.settings.IncognitoState
import java.io.File
import java.nio.file.Files
import java.nio.file.StandardCopyOption
import java.security.MessageDigest
import kotlinx.coroutines.*

internal object SharedHabits {
    private const val ENABLED = "shared_habits_v1"
    private const val OWNER = "shared_habits_owner_v1"
    private val lock = Any()
    private data class View(
        val account: String,
        val votes: Map<String,Map<String,Int>>,
        val pairs: Map<String,Map<String,Int>>
    )
    @Volatile private var app: Context? = null
    @Volatile private var current: View? = null
    private fun prefs(c: Context) = c.getSharedPreferences(CloudSelection.PREFS, 0)
    private fun binding(id: String) = MessageDigest.getInstance("SHA-256").digest(id.toByteArray())
        .joinToString("") { "%02x".format(it) }
    fun enabled(c: Context): Boolean {
        if (!prefs(c).getBoolean(ENABLED, true)) return false
        val bound = prefs(c).getString(OWNER, null) ?: return true
        val account = runCatching { BaiduAccount.identity(c) }.getOrNull() ?: return false
        return bound == binding(account)
    }
    fun toggle(c: Context, on: Boolean) {
        if (!on) current = null
        prefs(c).edit().putBoolean(ENABLED,on).apply()
        PhraseSharing.reset(c)
        HabitCloud.syncNow(c)
    }
    private fun matches(c: Context, account: String): Boolean =
        CloudSelection.selected(c) == CloudProvider.BAIDU && BaiduAccount.configured(c) &&
            runCatching { BaiduAccount.identity(c) == account }.getOrDefault(false) && enabled(c)

    private fun bind(c: Context, account: String): Boolean {
        if (!matches(c, account)) return false
        val p = prefs(c)
        if (!p.contains(OWNER) && !p.edit().putString(OWNER, binding(account)).commit()) return false
        return matches(c, account)
    }

    fun start(c: Context) {
        val context = c.applicationContext
        app = context
        ShortCodeMemory.start(context)
        PhraseSharing.reset(context)
        CoroutineScope(Dispatchers.IO).launch {
            runCatching {
                val account = BaiduAccount.identity(context)
                if (matches(context,account)) {
                    val device = HabitCloud.deviceId(context,account)
                    synchronized(lock) {
                        val disk = File(context.noBackupFilesDir, "shared-habits-" + device)
                        if (current == null && disk.isFile && disk.length() in 1..262144 && matches(context,account))
                            current = view(account,HabitFormat.decode(device,disk.readBytes()))
                    }
                }
            }
            HabitCloud.start(context)
        }
    }

    /** This signal never stores another copy of the sentence or increments a vote. */
    fun recordPair(previousCommit: String, text: String) {
        if (app != null && !IncognitoState.active && !SensitiveLearning.contextBlocked() &&
            HabitFormat.link(previousCommit, text) != null) HabitCloud.changed()
    }
    private fun visible(): View? {
        val data = current ?: return null
        val c = app ?: return null
        if (IncognitoState.active || SensitiveLearning.contextBlocked() ||
            CloudSelection.selected(c) != CloudProvider.BAIDU || !BaiduAccount.configured(c) || !prefs(c).getBoolean(ENABLED,true) ||
            runCatching { BaiduAccount.identity(c) }.getOrNull() != data.account) return null
        return data
    }
    fun remoteVotes(code: String) = visible()?.votes?.get(code).orEmpty()
    fun remotePairs() = visible()?.pairs.orEmpty()
    private fun view(account: String, counts: HabitFormat.Counts): View {
        val votes = counts.keys.entries.groupBy { it.key.code.toString() }
            .mapValues { (_,group) -> group.associate { it.key.word.toString() to it.value } }
        val pairs = counts.pairs.entries.groupBy { HabitFormat.terms[it.key.left] }
            .mapValues { (_,group) -> group.associate { HabitFormat.terms[it.key.right] to it.value } }
        return View(account,votes,pairs)
    }

    internal fun approvedPairs(local: List<PersonalContinuation>) = local.asSequence()
        .filter { it.count >= 2 && it.context.length <= 8 && it.text.length <= 8 }
        .mapNotNull { row -> HabitFormat.link(row.context,row.text)?.let { it to row.count.coerceAtMost(HabitFormat.MAX_VOTES) } }
        .sortedWith(compareByDescending<Pair<HabitFormat.Link,Int>> { it.second }
            .thenBy { it.first.left }.thenBy { it.first.right })
        .take(HabitFormat.MAX_PAIRS).toMap()

    fun outgoing(c: Context, account: String, previous: HabitFormat.Counts? = null): ByteArray? {
        if (!matches(c,account)) return null
        val self = HabitCloud.deviceId(c,account)
        val keys = ShortCodeMemory.shareable(previous?.keys.orEmpty()) ?: return null
        val pairs = approvedPairs(AssociationManager.learningCache(c).localPhraseCounts())
        if (!synchronized(lock) { bind(c,account) }) return null
        return HabitFormat.encode(self, HabitFormat.Counts(keys,pairs))
    }

    fun applyRemote(c: Context, account: String, shards: Map<String,ByteArray>): Boolean {
        if (!matches(c,account)) return false
        val self = HabitCloud.deviceId(c,account)
        val all = HabitFormat.merge(shards,self)
        val counts = all.copy(pairs = all.pairs.entries.sortedWith(
            compareByDescending<Map.Entry<HabitFormat.Link,Int>> { it.value }
                .thenBy { it.key.left }.thenBy { it.key.right }
        ).take(HabitFormat.MAX_PAIRS).associate { it.key to it.value })
        val rendered = view(account,counts)
        val bytes = HabitFormat.encode(self,counts)
        synchronized(lock) {
            if (!bind(c,account)) return false
            val target = File(c.noBackupFilesDir,"shared-habits-" + self)
            if (current != rendered || !target.isFile) {
                val temp = File(target.path + ".tmp")
                try {
                    temp.outputStream().use { it.write(bytes); it.fd.sync() }
                    if (!matches(c,account)) return false
                    Files.move(temp.toPath(),target.toPath(),StandardCopyOption.REPLACE_EXISTING,StandardCopyOption.ATOMIC_MOVE)
                } finally { temp.delete() }
            }
            if (!matches(c,account)) return false
            current = rendered
            return true
        }
    }
}
