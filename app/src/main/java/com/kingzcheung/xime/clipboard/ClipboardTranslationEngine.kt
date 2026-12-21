package com.kingzcheung.xime.clipboard

import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.cancel
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.delay
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.launch
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withTimeoutOrNull

/** Serial translation with bounded storage and a budget for the entire record, not each chunk. */
internal class ClipboardTranslationEngine(
    private val now: () -> Long,
    private val budgetMs: Long = 60_000,
    private val cooldownMs: Long = 60_000,
    private val capacity: Int = 64,
    private val maxOutputCharacters: Int = 16_000,
) {
    init { require(budgetMs > 0 && cooldownMs > 0 && capacity > 0 && maxOutputCharacters > 0) }

    private val mutex = Mutex()
    private fun <V> boundedMap() = object : LinkedHashMap<String, V>(capacity, .75f, true) {
        override fun removeEldestEntry(eldest: MutableMap.MutableEntry<String, V>?) = size > capacity
    }
    private val cache = boundedMap<String>()
    private val failures = boundedMap<Long>()

    suspend fun translate(text: String, allowed: () -> Boolean, part: suspend (String) -> String): String {
        require(ClipboardTranslationPolicy.eligible(text))
        return mutex.withLock {
            suspend fun checkAllowed() {
                currentCoroutineContext().ensureActive()
                if (!allowed()) throw CancellationException("Clipboard translation is private")
            }
            // Recheck after waiting for another record; the editor may have become private meanwhile.
            checkAllowed()
            cache[text]?.let { return@withLock it }
            check(failures[text]?.let { now() - it >= cooldownMs } != false) { "翻译暂不可用，请稍后重试" }
            try {
                val result = withTimeoutOrNull(budgetMs) {
                    coroutineScope {
                        // IncognitoState is volatile rather than Compose state. Cancel an active provider
                        // request even when changing the editor has not recomposed the visible card yet.
                        val privacyWatch = launch {
                            while (true) {
                                delay(100)
                                if (!allowed()) {
                                    this@coroutineScope.cancel(CancellationException("Clipboard translation is private"))
                                    return@launch
                                }
                            }
                        }
                        try {
                            val output = StringBuilder()
                            for (chunk in ClipboardTranslationPolicy.chunks(text)) {
                                checkAllowed()
                                val translated = part(chunk)
                                checkAllowed()
                                check(translated.isNotBlank()) { "翻译未完整返回，请稍后重试" }
                                val separator = if (output.isEmpty()) 0 else 1
                                check(translated.length <= maxOutputCharacters - output.length - separator) {
                                    "译文过长，请缩短原文后重试"
                                }
                                if (separator != 0) output.append('\n')
                                output.append(translated)
                            }
                            output.toString()
                        } finally { privacyWatch.cancel() }
                    }
                } ?: error("翻译超时，请稍后重试")
                checkAllowed()
                cache[text] = result
                failures.remove(text)
                result
            } catch (cancelled: CancellationException) {
                // Leaving a card or entering incognito is not a failed translation attempt.
                throw cancelled
            } catch (error: Exception) {
                failures[text] = now()
                throw error
            }
        }
    }
}
