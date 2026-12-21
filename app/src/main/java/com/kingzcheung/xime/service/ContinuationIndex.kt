package com.kingzcheung.xime.service

import java.io.DataInputStream
import java.io.InputStream
import java.util.zip.GZIPInputStream

/** One immutable page per final character pair. Called from the prediction worker only. */
internal class ContinuationIndex(private val open: () -> InputStream) {
    private val pages = LinkedHashMap<Int, String>(8, 0.75f, true)
    private val offsets by lazy {
        DataInputStream(open().buffered()).use { input ->
            require(input.readInt() == 0x43594c31)
            IntArray(2049) { input.readInt() }
        }
    }

    @Synchronized private fun page(id: Int): String {
        pages[id]?.let { return it }
        val start = offsets[id]
        val size = offsets[id + 1] - start
        require(start >= 8200 && size in 1..524288)
        val bytes = ByteArray(size)
        DataInputStream(open()).use { input ->
            require(input.skipBytes(start) == start)
            input.readFully(bytes)
        }
        val text = GZIPInputStream(bytes.inputStream()).bufferedReader().use { it.readText() }
        if (pages.size >= 6) pages.remove(pages.keys.first())
        pages[id] = text
        return text
    }

    fun next(text: String): String? {
        val part = stem(text)
        if (part.length < 2) return null
        val n = part.length
        val content = page((31 * part[n - 2].code + part.last().code) and 2047)
        for (len in minOf(n, 18) downTo 2) {
            if (len < n && len < 5) break
            val token = "\n" + part.takeLast(len) + "\t"
            val index = content.indexOf(token)
            if (index >= 0) {
                val start = index + token.length
                return content.substring(start, content.indexOf('\n', start))
            }
        }
        return null
    }

    companion object {
        fun stem(text: String) = text.takeLast(25).trimEnd { it in "，。！？；：、,.!?;:“”‘’》」』… \n" }
            .takeLastWhile { it in '一'..'鿿' }
    }
}

internal fun canPredictOrContinue(text: String) =
    canPredictAfter(text) || ContinuationIndex.stem(text).length >= 2
