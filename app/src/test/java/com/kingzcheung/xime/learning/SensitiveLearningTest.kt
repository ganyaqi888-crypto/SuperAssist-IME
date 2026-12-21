package com.kingzcheung.xime.learning

import org.junit.Assert.*
import org.junit.Test

class SensitiveLearningTest {
    @Test fun blocksSensitiveTopicsAndObfuscation() {
        for (value in listOf("這是個人隱私", "私人資料", "個人闢・謠", "我想澄清", "這不是我幹的",
            "個人怪癖", "我的習慣", "我喜歡", "我討厭", "性 癖", "色。情", "性\u200B騷擾", "成人網站",
            "Ｓ．ｅ Ｘ", "p-o-r-n", "Sexual", "暴力", "槍 擊", "殺人", "暴 打", "家暴", "自殘")) {
            assertTrue(value, SensitiveLearning.blocked(value))
        }
    }

    @Test fun blocksIdentifiersAndCredentials() {
        for (value in listOf("身份證", "身分證號", "帳號是", "銀行卡", "聯繫方式", "住址是我家地址",
            "測試@example.invalid", "私人密碼", "验-证-码", "P.a.S.s.W.o.R.d", "API_KEY",
            "000-0000-0000", "００００ ００００ ００００ ００００", "00000000000000000X",
            "0000", "Abcd#1234", "NotReal000", "x".repeat(1025))) {
            assertTrue(value.take(24), SensitiveLearning.blocked(value))
        }
    }

    @Test fun preservesOrdinaryWordsAndShortCodes() {
        for (value in listOf("", "的", "都", "d", "3", "性能", "系統性能", "性质", "个性", "性格开朗",
            "人性化设计", "可靠性", "性价比", "灵活性", "杀毒软件", "秒杀优惠", "2026", "CyIME",
            "iPhone", "GPT4", "Abc123", "Sussex", "experience", "这是普通工作消息")) {
            assertFalse(value, SensitiveLearning.blocked(value))
        }
    }

    @Test fun previewDoesNotModifyContextAndOnlyAcceptedFragmentsJoin() {
        var now = 0L
        val window = SensitiveLearning.Window { now }
        assertFalse(window.accept("我"))
        assertFalse(window.accept("的密"))
        assertFalse(window.accept("·"))
        assertTrue(window.preview("碼"))
        assertFalse(window.active())
        assertFalse(window.preview("度"))
        assertTrue(window.accept("碼"))
        assertTrue(window.active())
        assertTrue(window.preview("测"))
        assertTrue(window.accept("测"))
        assertTrue(window.accept("。"))
        assertTrue(window.active())
        assertFalse(window.preview("常规输入"))
        assertFalse(window.accept("常规输入"))
        assertFalse(window.active())
        assertTrue(window.accept("暴力"))
        now += 30_001L
        assertFalse(window.active())
        assertFalse(window.accept("普通"))
        assertTrue(window.accept("我喜欢"))
        window.clear()
        assertFalse(window.active())
        assertFalse(window.accept("色"))
        window.clear()
        assertFalse(window.accept("情"))
    }

    @Test fun latinAndNumberFragmentsAndBoundedProtection() {
        val window = SensitiveLearning.Window { 1L }
        assertFalse(window.accept("pA-ss"))
        assertTrue(window.accept("worD"))
        assertTrue(window.accept("字".repeat(32)))
        assertFalse(window.accept("新"))
        assertFalse(window.accept("000"))
        assertTrue(window.accept(" 000"))
        assertTrue(window.active())
    }

    @Test fun replacementUsesAcceptedEnglishCompletionWithoutDuplicatingThePrefix() {
        val window = SensitiveLearning.Window { 1L }
        assertFalse(window.accept("my"))
        assertFalse(window.accept("se"))
        assertTrue(window.replace("se", "Secret "))
        assertTrue(window.active())
        window.clear()
        assertFalse(window.accept("ex"))
        assertFalse(window.replace("ex", "example"))
        assertFalse(window.active())
    }

    @Test fun temporaryNativeSwitchResetsOnSuccessAndFailure() {
        val events = mutableListOf<Boolean>()
        assertEquals("visible", SensitiveLearning.guarded({ events.add(it) }) {
            assertEquals(listOf(true), events)
            "visible"
        })
        assertEquals(listOf(true, false), events)
        events.clear()
        val failure = runCatching {
            SensitiveLearning.guarded({ events.add(it) }) { error("simulated selection failure") }
        }
        assertTrue(failure.isFailure)
        assertEquals(listOf(true, false), events)
    }
}
