package com.kingzcheung.xime.learning

import android.content.Context
import java.nio.file.Files
import java.nio.file.StandardCopyOption
import com.kingzcheung.xime.settings.IncognitoState
import java.io.File
import java.io.FileNotFoundException
import java.security.MessageDigest
import java.util.concurrent.Executors

/** Local votes and downloaded votes stay separate. Only the filtered ballot can leave this store. */
internal object ShortCodeMemory {
    @Volatile private var storage: ShortCodeStore? = null

    @Volatile private var local: LocalPhraseVotes? = null
    @Volatile var localEnabled = false
    fun phrasesEnabled() = PhraseSharing.active() || (local != null && localEnabled)
    fun acceptsPhrase(code: String, word: String) = !SensitiveLearning.blocked(word) &&
        if (PhraseSharing.active()) PhraseSharing.approved(code,word)
        else localEnabled && local?.accepts(code,word) == true
    private fun phraseEdit(code: String, word: String, forget: Boolean) =
        if (PhraseSharing.active()) PhraseSharing.edit(code,word,forget)
        else if (localEnabled) local?.edit(code,word,forget) else null

    @Synchronized
    fun start(context: Context) {
        if (storage != null) return
        val app = context.applicationContext
        val io = Executors.newSingleThreadExecutor { task ->
            Thread(task, "ime-short-code").apply { isDaemon = true }
        }
        storage = ShortCodeStore({ File(app.noBackupFilesDir, "short_code_v1.json") }, io)
        localEnabled = com.kingzcheung.xime.settings.SettingsPreferences.localPhraseEnabled(app)
        val file by lazy { android.util.AtomicFile(File(app.noBackupFilesDir,"local_phrase_v1.bin")) }
        local = LocalPhraseVotes(io,
            { app.assets.open(PhraseBook.ASSET).use { PhraseBook(it.readBytes()) } },
            { try { file.readFully() } catch (_: FileNotFoundException) { null } },
            { bytes ->
                val stream = file.startWrite()
                try { stream.write(bytes); file.finishWrite(stream) }
                catch (error: Exception) { file.failWrite(stream); throw error }
            })

    }

    fun preferred(code: String): String? {
        if (IncognitoState.active || SensitiveLearning.contextBlocked()) return null
        if (code.length > 1) return if (PhraseSharing.active()) PhraseSharing.preferred(code)
            else if (localEnabled) local?.preferred(code)?.takeUnless { SensitiveLearning.blocked(it) } else null
        val current = storage ?: return null
        val remote = SharedHabits.remoteVotes(code)
        if (remote.isNotEmpty()) HabitFormat.choose(current.ballot(code), remote)?.let { return it }
        return current.preferred(code)?.takeUnless { SensitiveLearning.blocked(it) }
    }

    fun shareable(previous: Map<HabitFormat.Key,Int>) = storage?.shareable(previous)

    fun record(code: String, word: String): Boolean =
        !IncognitoState.active && !SensitiveLearning.contextBlocked() && !SensitiveLearning.blocked(word) &&
            if (code.length > 1) phraseEdit(code,word,false) != null
            else (storage?.change(code, word, false) == true).also { if (it) HabitCloud.changed() }

    fun recordWithUndo(code: String, word: String): (() -> Unit)? =
        if (IncognitoState.active || SensitiveLearning.contextBlocked() || SensitiveLearning.blocked(word)) null
        else if (code.length > 1) phraseEdit(code,word,false)
        else storage?.recordWithUndo(code, word)?.let { undo ->
            HabitCloud.changed()
            val revert: () -> Unit = { undo(); HabitCloud.changed() }
            revert
        }

    fun forget(code: String, word: String): Boolean =
        !IncognitoState.active && if (code.length > 1) phraseEdit(code,word,true) != null
        else (storage?.change(code, word, true) == true).also { if (it) HabitCloud.changed() }
}

/** The serial executor owns disk I/O. Publish an in-memory edit immediately once loaded.
 * Input arriving during a cold start is replayed after the read, never over an empty file.
 */
internal class ShortCodeStore(
    private val location: () -> File,
    private val io: java.util.concurrent.Executor,
) {
    private val monitor = Any()
    private var loaded: ShortCodePreference? = null
    private var dirty = false
    private var scheduled = false
    private var generation = 0L
    private val disk by lazy { location() }
    // The v1 preferences remain unchanged for upgrades and rollback. This companion stores
    // only explicitly superseded single-key slots, never words, accounts or raw input.
    private val retired = mutableSetOf<Char>()
    private val retirementFile by lazy { File(disk.parentFile,disk.name+".retired") }
    private fun digest(bytes: ByteArray) = MessageDigest.getInstance("SHA-256").digest(bytes)
    private fun readRetirements(bytes: ByteArray): Set<Char> = runCatching {
        if (retirementFile.length() !in 33L..66L) return emptySet()
        val marker = retirementFile.inputStream().use { input ->
            val buf = ByteArray(66)
            var length = 0
            while (length < buf.size) {
                val count = input.read(buf,length,buf.size-length)
                if (count < 0) break
                if (count == 0) return emptySet()
                length += count
            }
            if (length < 33 || input.read() != -1) return emptySet()
            buf.copyOf(length)
        }
        val codes = marker.drop(32).map { it.toInt().toChar() }
        if (codes.any { it !in 'a'..'z' && it !in '2'..'9' }) return emptySet()
        if (!MessageDigest.isEqual(marker.copyOfRange(0,32),digest(bytes+marker.copyOfRange(32,marker.size)))) return emptySet()
        codes.toSet()
    }.getOrDefault(emptySet())
    private fun replaceFile(path: File, bytes: ByteArray) {
        val tmp = File(path.parentFile, path.name + ".tmp")
        try {
            tmp.outputStream().use { stream ->
                stream.write(bytes)
                stream.fd.sync()
            }
            Files.move(tmp.toPath(), path.toPath(),
                StandardCopyOption.ATOMIC_MOVE, StandardCopyOption.REPLACE_EXISTING)
        } finally { tmp.delete() }
    }
    private class PendingEdit(val code: String, val word: String, val forget: Boolean, val undoable: Boolean) {
        var undo: (() -> Unit)? = null
    }
    private val pending = ArrayDeque<PendingEdit>()
    private var loading = true

    init { io.execute { load() } }

    // Caller holds monitor. Cold edits must wait for the existing ballot, never for disk on the UI thread.
    private fun enqueue(edit: PendingEdit): Boolean {
        if (pending.size >= 64) return false
        pending.addLast(edit)
        if (!loading) {
            loading = true
            io.execute { load() }
        }
        return true
    }

    private fun load() {
        var cleared = emptySet<Char>()
        val restored = try {
            try {
                disk.bufferedReader(Charsets.UTF_8).use { reader ->
                    require(disk.length() <= 65536)
                    val json = reader.readText()
                    ShortCodePreference.decode(json).also { cleared=readRetirements(json.toByteArray(Charsets.UTF_8)) }
                }
            } catch (missing: FileNotFoundException) {
                if (disk.exists()) throw missing
                ShortCodePreference()
            }
        } catch (_: Exception) {
            // Preserve unreadable data. A later input will retry the read.
            null
        }
        synchronized(monitor) {
            loading = false
            loaded = restored
            if (restored != null) {
                retired.clear()
                retired.addAll(cleared)
                while (pending.isNotEmpty()) {
                    val edit = pending.removeFirst()
                    if (edit.undoable && pending.isEmpty()) edit.undo = recordWithUndo(edit.code, edit.word)
                    else change(edit.code, edit.word, edit.forget)
                }
            } else pending.clear()
        }
    }

    fun preferred(code: String): String? = synchronized(monitor) { loaded?.preferred(code) }
    fun ballot(code: String) = synchronized(monitor) { loaded?.ballot(code).orEmpty() }
    fun shareable(previous: Map<HabitFormat.Key, Int>): Map<HabitFormat.Key, Int>? = synchronized(monitor) {
        if (dirty) return null // a failed or incomplete write must not change a cloud ballot
        val current = loaded?.shareable() ?: return null
        val replaced = current.keys.mapTo(mutableSetOf()) { it.code } + retired
        previous.filterKeys { it.code !in replaced } + current
    }

    private fun hasVotes(model: ShortCodePreference, code: String) =
        model.ballot(code).any { (word, _) -> HabitFormat.key(code,word) != null }

    fun change(code: String, word: String, forget: Boolean): Boolean {
        if (!ShortCodePreference.accepts(code, word)) return false
        synchronized(monitor) {
            val model = loaded
            if (model == null) {
                // Never report a completed deletion while the read is pending.
                return enqueue(PendingEdit(code, word, forget, false)) && !forget
            }
            if (!forget && skipSettled(model, code, word)) return false
            return applyChange(model, code, word, forget)
        }
    }

    // Under monitor. A new selection invalidates the last undo even if no votes changed.
    private fun skipSettled(model: ShortCodePreference, code: String, word: String): Boolean {
        if (dirty || !model.isSettled(code, word)) return false
        generation++
        return true
    }

    private fun applyChange(model: ShortCodePreference, code: String, word: String, forget: Boolean): Boolean {
        val previouslyShared = hasVotes(model, code)
        val changed = if (forget) model.forget(code, word) else model.record(code, word)
        if (changed) {
            if (hasVotes(model, code)) retired.remove(code.single())
            else if (previouslyShared) retired.add(code.single())
            dirty = true
            generation++
        }
        if (dirty && !scheduled) {
            scheduled = true
            io.execute { persist() }
        }
        return changed
    }

    fun recordWithUndo(code: String, word: String): (() -> Unit)? {
        if (!ShortCodePreference.accepts(code, word)) return null
        synchronized(monitor) {
            val model = loaded
            if (model == null) {
                val edit = PendingEdit(code, word, forget = false, undoable = true)
                if (!enqueue(edit)) return null
                return {
                    synchronized(monitor) {
                        if (pending.lastOrNull() === edit) pending.removeLast()
                        else edit.undo?.invoke()
                        edit.undo = null
                    }
                }
            }
            if (skipSettled(model, code, word)) return null
            val undo = model.checkpoint(code)
            val wasRetired = code.length == 1 && code[0] in retired
            if (!applyChange(model, code, word, false)) return null
            val after = generation
            return {
                synchronized(monitor) {
                    if (after == generation) {
                        val previouslyShared = hasVotes(model,code)
                        undo()
                        if (wasRetired || (previouslyShared && !hasVotes(model, code))) retired.add(code.single())
                        else retired.remove(code.single())
                        generation++
                        dirty = true
                        if (!scheduled) {
                            scheduled = true
                            io.execute { persist() }
                        }
                    }
                }
            }
        }
    }

    private fun persist() {
        val (version, json, cleared) = synchronized(monitor) {
            Triple(generation,checkNotNull(loaded).encode(),retired.sorted().map { it.code.toByte() }.toByteArray())
        }
        val saved = runCatching {
            val bytes = json.toByteArray(Charsets.UTF_8)
            // If a write is interrupted, a marker can only apply to its exact v1 snapshot.
            if (cleared.isNotEmpty() || retirementFile.exists()) {
                replaceFile(retirementFile, digest(bytes+cleared)+cleared)
            }
            replaceFile(disk,bytes)
            true
        }.getOrDefault(false)
        synchronized(monitor) {
            scheduled = false
            if (version == generation) {
                dirty = !saved
            } else {
                scheduled = true
                io.execute { persist() }
            }
        }
    }
}
