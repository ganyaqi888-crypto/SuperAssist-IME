package com.kingzcheung.xime.service
import java.io.File
import org.junit.Assert.*
import org.junit.Test

class ContinuationIndexTest {
    @Test fun voiceTypingAndChaining() {
        val data = File("src/learning/assets/continuations/lines.cidx")
        var opened = 0
        val index = ContinuationIndex { opened++; data.inputStream() }
        assertNull(index.next("1234"))
        assertEquals(0, opened)
        for (suffix in listOf("", "。", "，", "！", "。”", "...")) {
            assertTrue(canPredictOrContinue("床前明月光" + suffix))
            assertEquals("疑是地上霜", index.next("床前明月光" + suffix))
        }
        assertEquals(2, opened)
        assertEquals("举头望明月", index.next("床前明月光。疑是地上霜"))
        assertEquals("低头思故乡", index.next("疑是地上霜举头望明月，"))
        assertEquals("春天还会远吗", index.next("冬天来了。"))
        assertEquals("如听一席话", index.next("听君一席话！"))
        assertNull(index.next("客户还没给定金。"))
        assertNull(index.next("床前明月光下"))
        assertFalse(canPredictOrContinue("hello."))
    }
}