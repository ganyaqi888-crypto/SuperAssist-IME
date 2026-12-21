package com.kingzcheung.xime.learning

import org.junit.Assert.*
import org.junit.Test

class EnglishLearningTest {
    @Test fun replacesOnlyCompositionInPreview() {
        val value = LearningText("明天womenjian", 11, 11, 2, 11, "我们见", "womenjian", 1)
        assertEquals("明天我们见", value.source())
        assertEquals("明天womenjian", value.raw)
    }
    @Test fun committedChineseIsStillTranslated() {
        assertEquals("我们明天见", LearningText("我们明天见", 5, 5, -1, -1, "", "", 1).source())
    }
    @Test fun unsafeSnapshotsHaveNoTranslation() {
        assertNull(LearningText("秘密", 3, 3, 0, 2, "", "", 1).source())
        assertNull(LearningText("拼音", 2, 2, 0, 9, "中文", "", 1).source())
        assertNull(LearningText("中".repeat(MessageTranslation.MAX_SOURCE + 1), 0, 0, -1, -1, "", "", 1).source())
        assertEquals("English", LearningText("English", 7, 7, -1, -1, "", "", 1).source())
    }
    @Test fun sameTextInNewEditorIsDifferentOwner() {
        val old = LearningText("你好", 2, 2, -1, -1, "", "", 1)
        assertNotEquals(old, old.copy(session = 2))
        assertNotEquals(old, old.copy(selectionStart = 0))
        assertNotEquals(old, old.copy(raw = "您好"))
    }
    @Test fun appleHasSoundGroupsNotFiveLetterNames() {
        val groups = Phonics.align("apple", listOf("AE1", "P", "AH0", "L"))
        assertEquals(listOf("a", "pp", "le"), groups.map { it.letters })
        assertEquals(listOf("æ", "p", "əl"), groups.map { it.sound })
    }
    @Test fun digraphsAndSilentEArePronunciationChecked() {
        assertEquals(listOf("sh", "ee", "p"), Phonics.align("sheep", listOf("SH","IY1","P")).map { it.letters })
        assertEquals(listOf("m","a","k","e"), Phonics.align("make", listOf("M","EY1","K")).map { it.letters })
        assertEquals("静音字母", Phonics.align("make", listOf("M","EY1","K")).last().kind)
        assertTrue(Phonics.align("apple", listOf("B","IY1")).isEmpty())
    }
    @Test fun contractionsRemainWordsAndUnknownWordsAreNotInvented() {
        assertEquals(listOf("we'll","see","you","tomorrow"), Phonics.words("We'll see you tomorrow. We'll!"))
        assertTrue(Phonics.entry("unknown", emptyMap()).pronunciations.isEmpty())
    }
}
