package com.kingzcheung.xime.service

import android.content.Context
import com.kingzcheung.xime.handwriting.HanziPinyin
import java.text.Normalizer
import java.util.concurrent.atomic.AtomicBoolean
import java.util.zip.GZIPInputStream
import kotlin.concurrent.thread

/** A final pass over one utterance. Nothing from the editor or a previous utterance is consulted. */
internal class VoiceContext(private val pronunciation: (Char) -> String?) {
    private val exact = HashSet<String>()
    private val repairs = HashMap<String, Char>()
    private val readings = HashMap<Char, String>()
    private fun sound(c: Char) = readings.getOrPut(c) {
        val raw = pronunciation(c)?.substringBefore('/') ?: return@getOrPut ""
        Normalizer.normalize(raw, Normalizer.Form.NFD).filter { it in 'a'..'z' || it == '\u0308' }
    }

    // One interior substitution, matching pronunciation and literal neighbours on BOTH sides.
    // An ambiguous pattern is permanently disabled even if a later row has more votes.
    fun add(phrase: String, strong: Boolean) {
        if (phrase.length !in 4..6 || phrase.any { it !in '一'..'鿿' }) return
        exact.add(phrase)
        if (!strong) return
        for (i in 1 until phrase.lastIndex) {
            val c = phrase[i]
            if (c in protected || sound(c).isEmpty()) continue
            val key = phrase.replaceRange(i, i+1, "*")
            val old = repairs[key]
            repairs[key] = if (old == null || old == c) c else '\u0000'
        }
    }

    internal fun load(rows: Sequence<String>) {
        rows.forEach { row ->
            val first = row.indexOf('\t')
            val second = row.indexOf('\t', first+1)
            val third = row.indexOf('\t', second+1)
            if (first < 1 || second !in 5..7 || third <= second) return@forEach
            val count = row.substring(second+1, third).toIntOrNull() ?: return@forEach
            val total = row.substring(third+1).toIntOrNull() ?: return@forEach
            if (count < 4) return@forEach
            add(row.substring(0, first) + row.substring(first+1, second),
                count >= 30 && count.toLong()*10 >= total)
        }
    }

    // The speech recognizer joins chunks with spaces. Retain pause markers for formatting.
    fun correct(text: String): String {
        if (' ' !in text || text.length > 8192) return contiguous(text)
        val joined = text.filterNot { it == ' ' }
        val fixed = contiguous(joined)
        if (fixed == joined) return text
        var i = 0
        return buildString(text.length) {
            for (c in text) append(if (c == ' ') c else fixed[i++])
        }
    }

    @Synchronized private fun contiguous(text: String): String {
        if (text.length < 4 || text.length > 8192) return text
        val result = text.toCharArray()
        val protectedSpan = BooleanArray(text.length)
        for (width in 6 downTo 4) for (start in 0..text.length-width) {
            if (text.substring(start, start+width) in exact)
                protectedSpan.fill(true, start, start+width)
        }
        val proposed = CharArray(text.length)
        for (width in 6 downTo 4) for (start in 0..text.length-width) {
            val phrase = text.substring(start, start+width)
            if (phrase.any { it !in '一'..'鿿' }) continue
            for (inside in 1 until width-1) {
                val pos = start + inside
                val c = text[pos]
                if (protectedSpan[pos] || c in protected) continue
                val other = repairs[phrase.replaceRange(inside, inside+1, "*")] ?: continue
                if (other == '\u0000' || other == c || sound(other) != sound(c)) continue
                proposed[pos] = if (proposed[pos] == '\u0000' || proposed[pos] == other) other else '*'
            }
        }
        for (i in 1 until text.lastIndex) if (proposed[i] != '\u0000' && proposed[i] != '*' &&
            proposed[i-1] == '\u0000' && proposed[i+1] == '\u0000') result[i] = proposed[i]
        return result.concatToString()
    }

    companion object {
        private const val protected = "零一二三四五六七八九十百千万亿两点年月日元角分不没无别未是否他她它您你我"
        private val loading = AtomicBoolean()
        @Volatile private var active: VoiceContext? = null
        fun ready() = active != null
        fun finish(text: String): String = active?.correct(text) ?: text
        fun warm(context: Context) {
            if (active != null || !loading.compareAndSet(false, true)) return
            val app = context.applicationContext
            thread(name = "voice-context", isDaemon = true, priority = Thread.MIN_PRIORITY) {
                try {
                    val table = HanziPinyin.readTable(app)
                    val index = VoiceContext { table.lookup(it.code) }
                    GZIPInputStream(app.assets.open("association/lccc-base-v1.bin")).bufferedReader().useLines { rows ->
                        index.load(rows)
                    }
                    active = index
                } catch (_: Exception) {
                    // A missing optional asset leaves the recognizer's final text unchanged.
                } finally { loading.set(false) }
            }
        }
    }
}
