package com.kingzcheung.xime.learning

import kotlinx.coroutines.*
import org.junit.Assert.*
import org.junit.Test

class MessageTranslationTest {
    @Test fun tenThousandSentencesStayOrderedAndEmojisStayOutOfModel() = runBlocking {
        val emoji = "👨‍👩‍👧‍👦"
        val input = "再确认。🙂\n已经收到。$emoji\n".repeat(5000)
        var calls = 0
        var progress = 0
        val actual = MessageTranslation.translate(input,{ assertTrue(it > progress); progress = it }) { part ->
            calls++
            when(part) {
                "再确认。" -> "Check again."
                "已经收到。" -> "Received."
                else -> error("unexpected model input")
            }
        }
        assertEquals(10000, calls)
        assertEquals(100, progress)
        assertEquals("Check again.🙂\nReceived.$emoji\n".repeat(5000), actual)
        val audio = MessageTranslation.audioParts(actual).toList()
        assertTrue(audio.first().length <= 46)
        assertEquals(10000, audio.size)
        assertTrue(audio.all { it == "Check again." || it == "Received." })
    }
    @Test fun literalSpansAndLongUnpunctuatedDraft() = runBlocking {
        val text = "请访问https://example.org/a确认[微笑]🇨🇳1️⃣" + "订单".repeat(2400)
        var count = 0
        val out = MessageTranslation.translate(text) {
            assertTrue(it.length <= 56 && it.all { c -> c in '一'..'鿿' })
            count += it.length
            "Received."
        }
        assertTrue(out.contains("https://example.org/a"))
        assertTrue(out.contains("[微笑]🇨🇳1️⃣"))
        assertEquals(4805, count)
    }
    @Test fun rejectLoopsRetryOnceAndCancel() = runBlocking {
        val bad = "A n , and n , and n , and , , and , , ,"
        val source = "我今天给您确认一下订单"
        assertFalse(MessageTranslation.plausible(source,bad))
        var calls = 0
        assertFalse(MessageTranslation.plausible(source, "We will check."))
        val good = MessageTranslation.translate(source) {
            assertEquals(source, it)
            if (++calls == 1) bad else "We will confirm your order today."
        }
        assertEquals(2, calls)
        assertEquals("We will confirm your order today.", good)
        val error = runCatching { MessageTranslation.translate(source) { bad } }.exceptionOrNull()
        assertTrue(error is IllegalStateException)
        var seen = 0
        val job = launch(start = CoroutineStart.UNDISPATCHED) {
            MessageTranslation.translate("确认。".repeat(10000)) { seen++; yield(); "Yes." }
        }
        job.cancelAndJoin()
        assertEquals(1,seen)
    }
}