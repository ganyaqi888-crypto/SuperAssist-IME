package com.kingzcheung.xime.learning

import java.util.concurrent.Executor

/** Reuse the approved vocabulary and collision rules without a cloud binding or a transport.
 * All mutations, including undo during cold startup, share the same serial executor. */
internal class LocalPhraseVotes(
    private val io: Executor,
    vocabulary: () -> PhraseBook,
    read: () -> ByteArray?,
    private val write: (ByteArray) -> Unit
) {
    // Local format marker, never used as a device identifier.
    private val marker = "0".repeat(32)
    @Volatile private var ballot: PhraseBallot? = null
    @Volatile private var book: PhraseBook? = null
    private var saving = false
    init {
        io.execute {
            runCatching {
                val words = vocabulary()
                val data = PhraseBallot(words)
                read()?.let { data.restore(marker, it) }
                ballot = data
                book = words
            }
            // On a damaged file leave it intact. Native IME learning remains available.
        }
    }
    fun accepts(code: String, word: String) = book?.id(code,word) != null
    fun preferred(code: String) = ballot?.preferred(code,0L)
    private fun saveSoon(data: PhraseBallot) {
        if (saving) return
        saving = true
        io.execute {
            saving = false
            runCatching { write(data.save(marker)) }
        }
    }
    fun edit(code: String, word: String, forget: Boolean): (() -> Unit)? {
        if (!accepts(code,word)) return null
        val data = ballot ?: return null
        var undo: (() -> Boolean)? = null
        io.execute {
            undo = data.edit(code,word,forget,0L)
            if (undo != null) saveSoon(data)
        }
        return { io.execute { if (undo?.invoke() == true) saveSoon(data) } }
    }
}