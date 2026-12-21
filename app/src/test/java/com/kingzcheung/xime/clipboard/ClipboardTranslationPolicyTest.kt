package com.kingzcheung.xime.clipboard

import org.junit.Assert.*
import org.junit.Test

class ClipboardTranslationPolicyTest {
    @Test fun ignoresChineseAndStandaloneLinksButRecognizesForeignScripts() {
        listOf("", "你好，123！", "https://example.com/a", "www.example.com").forEach {
            assertFalse(ClipboardTranslationPolicy.eligible(it))
        }
        listOf("Hello world", "こんにちは", "안녕하세요", "مرحبا", "Привет", "你好 hello").forEach {
            assertTrue(ClipboardTranslationPolicy.eligible(it))
        }
        assertFalse(ClipboardTranslationPolicy.eligible("a".repeat(12_001)))
    }
    @Test fun chunkingPreservesTextWithoutBreakingEmojiOrWordsWhenPossible() {
        val text = "word ".repeat(500) + "😀".repeat(1200) + " fin"
        val chunks = ClipboardTranslationPolicy.chunks(text)
        assertEquals(text, chunks.joinToString(""))
        assertTrue(chunks.all { it.length <= 1800 })
        assertTrue(chunks.none { it.last().isHighSurrogate() || it.first().isLowSurrogate() })
        assertTrue(chunks.first().endsWith(" "))
    }
    @Test fun emptyAndUnbrokenInputsAreBounded() {
        assertTrue(ClipboardTranslationPolicy.chunks("").isEmpty())
        val chunks = ClipboardTranslationPolicy.chunks("a".repeat(12000))
        assertEquals(12000, chunks.sumOf { it.length })
        assertTrue(chunks.all { it.length <= 1800 })
    }
}
