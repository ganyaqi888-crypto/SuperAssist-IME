package com.kingzcheung.xime.learning

import kotlinx.coroutines.runBlocking
import org.junit.Assert.*
import org.junit.Test

class DraftTranslationLocalTest {
    @Test fun localDoesNotChangeFactsOrProtectedSpans() = runBlocking {
        val source = "准备号了，报价 120 元。[微笑]😊"
        assertEquals(source.replace('号','好'), DraftTranslation.localCorrection(source) { it.replace('号','好') })
        for (bad in listOf("121","微哭","💡","无法")) {
            val word = when(bad) { "121" -> "120"; "微哭" -> "微笑"; "💡" -> "😊"; else -> "准备" }
            assertEquals("", DraftTranslation.localCorrection(source) { it.replace(word,bad) })
        }
    }
    @Test fun punctuationAndRetryAreFast() {
        assertTrue(DraftTranslation.quietMs("可以。", false) < DraftTranslation.quietMs("可以", false))
        assertEquals(0L, DraftTranslation.quietMs("准备好了", true))
    }
    @Test fun tenThousandSentencesPreserveLineBreaks() = runBlocking {
        val line = "货物已准备号了，明天上午给您安排发货。😊\n"
        val long = line.repeat(10000)
        assertEquals(long.replace('号','好'), DraftTranslation.localCorrection(long) { it.replace('号','好') })
    }
}
