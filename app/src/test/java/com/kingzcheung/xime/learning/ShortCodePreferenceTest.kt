package com.kingzcheung.xime.learning

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class ShortCodePreferenceTest {
    private fun ShortCodePreference.pick(code: String, word: String, times: Int) {
        repeat(times) { assertTrue(record(code, word)) }
    }

    @Test fun fourPicksLeadOnlyTheirOwnCode() {
        val model = ShortCodePreference()
        repeat(3) {
            model.pick("d", "的", 1)
            model.pick("d", "都", 1)
        }
        assertNull(model.preferred("d"))
        model.pick("d", "的", 1)
        assertEquals("的", model.preferred("d"))
        assertNull(model.preferred("3"))
        assertNull(model.preferred("de"))
        model.pick("3", "都", 4)
        model.pick("s", "是", 4)
        assertEquals("都", model.preferred("3"))
        assertEquals("是", model.preferred("s"))
        assertEquals("的", model.preferred("d"))
    }

    @Test fun establishedChoiceSurvivesNoiseButCanBeChangedInEitherDirection() {
        var model = ShortCodePreference()
        model.pick("d", "的", 1000)
        model.pick("d", "都", 3)
        model.pick("d", "的", 1)
        model.pick("d", "都", 1)
        model.pick("d", "多", 1)
        model.pick("d", "都", 3)
        model.pick("3", "是", 400)
        model = ShortCodePreference.decode(model.encode())
        assertEquals("的", model.preferred("d"))
        model.pick("d", "都", 1)
        assertEquals("都", model.preferred("d"))
        model.pick("d", "的", 1)
        assertEquals("都", model.preferred("d"))
        model.pick("d", "的", 3)
        assertEquals("的", model.preferred("d"))
    }

    @Test fun rejectsPhrasesAndNonRawInputWithoutChangingEvidence() {
        val model = ShortCodePreference()
        model.pick("d", "的", 3)
        val saved = model.encode()
        for (code in listOf("", "D", " de", "de", "dou", "dd", "d'", "d ", "0", "1", "33", "３", "é")) {
            assertFalse(model.record(code, "的"))
            assertNull(model.preferred(code))
        }
        for (word in listOf("", "我的", "A", "3", "的 ", "。", "😀", "的\uFE0F", "\uD800", "\uDC00")) {
            assertFalse(model.record("d", word))
        }
        assertEquals(saved, model.encode())
        val reopened = ShortCodePreference.decode(saved)
        reopened.pick("d", "的", 1)
        assertEquals("的", reopened.preferred("d"))
        reopened.pick("9", "𠀀", 4)
        assertEquals("𠀀", ShortCodePreference.decode(reopened.encode()).preferred("9"))
    }

    @Test fun forgettingIsScopedAndClearDropsPendingChoicesToo() {
        val model = ShortCodePreference()
        model.pick("d", "的", 4)
        model.pick("3", "的", 4)
        model.pick("d", "多", 3)
        assertTrue(model.forget("d", "多"))
        assertFalse(model.forget("d", "多"))
        model.pick("d", "多", 1)
        assertEquals("的", model.preferred("d"))
        assertTrue(model.forget("d", "的"))
        assertNull(model.preferred("d"))
        assertEquals("的", model.preferred("3"))
        model.clear()
        assertEquals(ShortCodePreference().encode(), model.encode())
        model.pick("d", "多", 3)
        assertNull(model.preferred("d"))
    }

    @Test fun boundedDeterministicStateForAllKeys() {
        val model = ShortCodePreference()
        val codes = ('a'..'z') + ('2'..'9')
        for (code in codes) {
            model.pick(code.toString(), "中", 3)
            repeat(256) { model.pick(code.toString(), (0x4E80 + it).toChar().toString(), 1) }
        }
        val json = model.encode()
        assertTrue(json.length < 6000)
        val reopened = ShortCodePreference.decode(json)
        assertEquals(json, reopened.encode())
        for (code in codes) {
            reopened.pick(code.toString(), "中", 1)
            assertEquals("中", reopened.preferred(code.toString()))
        }
    }

    @Test fun rejectsBadSnapshotsInsteadOfLearningFromPartialRows() {
        for (bad in listOf(
            "", "null", "{}", "[]", "[2]", "[1]tail", "[1,{}]", "[1,[\"d\",\"\"]]",
            """[1,["de","的"]]""", """[1,["d","短语"]]""",
            """[1,["d","的"],["d","都"]]""", """[1,["d","",["都",0]]]""",
            """[1,["d","",["都",4]]]""", """[1,["d","",["都","1"]]]""",
            """[1,["d","",["都",2],["都",1]]]""", """[1,["d","的",["的",1]]]""",
            """[1,["d","的",["都",1],["多",1]]]""", " ".repeat(25000),
            "[".repeat(5000) + "]".repeat(5000), "[1]\u0000tail"
        )) {
            assertTrue(runCatching { ShortCodePreference.decode(bad) }.isFailure)
        }
    }
}
