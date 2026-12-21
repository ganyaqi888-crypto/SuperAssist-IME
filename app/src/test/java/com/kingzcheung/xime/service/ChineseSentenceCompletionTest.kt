package com.kingzcheung.xime.service

import org.junit.Assert.assertEquals
import org.junit.Test

class ChineseSentenceCompletionTest {
    private fun finishText(text: String, marks: VoiceMarks = VoiceMarks()) =
        normalizeVoiceText(text, keepMarks = true, marks = marks, completeChinese = true)

    @Test fun commandWithTimeAndNumber() {
        assertEquals("明天下午3点，把15箱发到深圳。", finishText("明天下午3点 把15箱发到深圳"))
        assertEquals("下午三点半，提醒我开会。", finishText("下午三点半提醒我开会"))
        assertEquals("明天把3.5箱货发走。", finishText("明天把3.5箱货发走"))
    }

    @Test fun modelAndDictationTakePriority() {
        listOf("明天下午三点，把15箱发到深圳。", "这批货能发吗！", "明天，记得开会。").forEach {
            assertEquals(it, finishText(it))
        }
        assertEquals("我到了，马上下来。", finishText("我到了逗号马上下来句号"))
        assertEquals("我们明天开会？", finishText("我们明天开会问号", VoiceMarks(question = false)))
    }

    @Test fun independentOptions() {
        val phrase = "明天下午三点把15箱发到深圳"
        assertEquals("明天下午三点，把15箱发到深圳", finishText(phrase, VoiceMarks(trailing = false)))
        assertEquals("明天下午三点，把15箱发到深圳", finishText(phrase, VoiceMarks(period = false)))
        assertEquals("明天下午三点 把15箱发到深圳。", finishText(phrase, VoiceMarks(comma = false)))
        assertEquals("今天可以发货吗", finishText("今天可以发货吗", VoiceMarks(question = false)))
        assertEquals("今天可以发货吗", finishText("今天可以发货吗？", VoiceMarks(question = false)))
    }

    @Test fun leaveNamesAndNonSentencesAlone() {
        listOf("", "张晓明", "超级助手输入法", "小米15", "13700001234", "广东省深圳市南山区",
            "今天下午三点", "Hello world").forEach { assertEquals(it, finishText(it)) }
        assertEquals("请访问example.com", completeChineseSentence("请访问example.com"))
    }
}
