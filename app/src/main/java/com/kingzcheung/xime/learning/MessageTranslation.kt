package com.kingzcheung.xime.learning

import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.ensureActive

/** No history outside the current editor. Keep native model calls small and preserve literal spans. */
internal object MessageTranslation {
    const val MAX_SOURCE = 240_000
    const val MAX_RESULT = 360_000
    private const val WINDOW = 56
    internal val protected = Regex(
        """https?://[^\s，。！？；\p{So}\u3400-\u9fff]+|[a-zA-Z0-9_.+-]{1,64}@[a-zA-Z0-9_.-]{1,253}\.[a-zA-Z]{2,}|[\d#*]\uFE0F?\u20E3|[\p{So}\x{1F000}-\x{1FAFF}\u200D\uFE0E\uFE0F\u20E3\x{E0020}-\x{E007F}]+|\[[^\[\]\r\n]{1,16}]|[\r\n]+"""
    )
    private val token = Regex("[a-zA-Z]+")
    private fun chinese(s: String) = s.any { it in '\u3400'..'\u9fff' }
    fun spoken(text: String) = protected.replace(text, " ").trim()
    fun plausible(source: String, result: String, reverse: Boolean = false): Boolean {
        if (!DraftTranslation.valid(source, result, reverse)) return false
        if (reverse) return true
        // A list of numbered order lines may legitimately repeat the same words in every row.
        val lines = if (source.count { it in "。！？\n" } >= 2)
            result.split(Regex("""[.!?\n]+""")).filter { token.containsMatchIn(it) }
        else listOf(result)
        return lines.isNotEmpty() && lines.all { line ->
            val words = token.findAll(line.lowercase()).map { it.value }.toList()
            if (words.isEmpty() || (lines.size == 1 && source.length >= 12 && words.size == 1 && words.first().length <= 2)) return@all false
            if (words.size >= 6 && words.count { it.length == 1 } * 2 >= words.size) return@all false
            if (words.size >= 7 && words.distinct().size <= 2) return@all false
            if (words.size >= 8 && words.groupingBy { it }.eachCount().values.max() * 2 >= words.size) return@all false
            for (i in words.indices) for (n in 2..5) {
                if (i + 2*n <= words.size && (0 until n).all { words[i+it] == words[i+n+it] }) return@all false
            }
            words.indices.none { i -> i >= 3 && (1..3).all { words[i-it] == words[i] } }
        }
    }

    private fun pieces(text: String, limit: Int): Sequence<String> = sequence {
        var start = 0
        while (start < text.length) {
            val cap = minOf(start + limit, text.length)
            var end = start
            var soft = -1
            while (end < cap) {
                val c = text[end++]
                if (c in "。！？!?；;") break
                if (c in "，,：:、 ") soft = end
            }
            if (end == cap && end < text.length && soft > start + limit / 3 && text[end-1] !in "。！？!?；;") end = soft
            if (text[end-1].isHighSurrogate() && end < text.length) end--
            yield(text.substring(start, end))
            start = end
        }
    }

    suspend fun translate(
        text: String, progress: (Int) -> Unit = {}, reverse: Boolean = false, model: suspend (String) -> String
    ): String {
        require(text.length <= MAX_SOURCE)
        val out = StringBuilder()
        var done = 0
        var percent = 0
        fun append(value: String) {
            check(out.length + value.length <= MAX_RESULT) { "译文过长，请分段处理" }
            out.append(value)
        }
        suspend fun translatePart(raw: String, retry: Boolean) {
            currentCoroutineContext().ensureActive()
            val input = raw.trim()
            if (if (reverse) !token.containsMatchIn(input) else !chinese(input)) { append(raw); return }
            val translated = model(input).trim()
            if (!plausible(input, translated, reverse)) {
                check(retry && input.length >= 8) { "离线译文可能有误，已保留原文，点按重试" }
                // Splitting an obligation or a negation can detach it from its object.
                if (BusinessGuard.manual(input)) translatePart(raw, false)
                else for (piece in pieces(raw, maxOf(4, input.length / 2))) translatePart(piece, false)
                return
            }
            if (!reverse && (out.lastOrNull()?.isLetterOrDigit() == true || out.lastOrNull() in listOf('.', '?', '!', ',', ';', ':'))) append(" ")
            append(translated)
            if (raw.last().isWhitespace()) append(" ")
        }
        suspend fun range(start: Int, end: Int) {
            for (part in pieces(text.substring(start, end), WINDOW)) {
                translatePart(part, true)
                done += part.length
                val next = done * 100 / text.length
                if (next > percent) { percent = next; progress(next) }
            }
        }
        var offset = 0
        for (span in protected.findAll(text)) {
            range(offset, span.range.first)
            append(span.value)
            done += span.value.length
            offset = span.range.last + 1
        }
        range(offset, text.length)
        currentCoroutineContext().ensureActive()
        if (percent < 100) progress(100)
        return out.toString()
    }

    fun audioParts(text: String): Sequence<String> = sequence {
        val clean = spoken(text)
        var start = 0
        while (start < clean.length) {
            val cap = minOf(clean.length, start + if (start == 0) 32 else 64)
            var end = start
            var space = -1
            while (end < cap) {
                val c = clean[end++]
                if (c.isWhitespace()) space = end
                if (c in ".!?;," && (end == clean.length || clean[end].isWhitespace())) break
            }
            if (end == cap && cap < clean.length && space > start) end = space
            if (clean[end-1].isHighSurrogate() && end < clean.length) end--
            val part = clean.substring(start, end).trim()
            if (part.any(Char::isLetterOrDigit)) yield(part)
            start = end
        }
    }
}
