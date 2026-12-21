package com.kingzcheung.xime.learning

import java.io.File
import org.junit.Assert.*
import org.junit.Test

class InlinePronunciationTest {
    @Test fun commonSentencesKeepAlignedHintsAndNormalSpelling() {
        listOf("The weather was good today.", "We'll see you tomorrow.",
            "I like to learn English.", "Thank you for your help.", "I'm really happy.").forEach { sentence ->
            val result = words(sentence)
            result.forEach { assertNotNull("Missing hint: ${it.text}", it.chineseHint) }
            assertLossless(sentence)
        }
    }
    private fun words(text: String, dict: Map<String, List<List<String>>> = dictionary) =
        InlinePronunciation.sentence(text, dict).filter { it.kind == InlinePronunciation.TokenKind.WORD }

    @Test fun idleExampleWorksBeforeDictionaryHasLoaded() {
        assertEquals("A Beautiful Day", InlinePronunciation.IDLE_EXAMPLE)
        val result = words(InlinePronunciation.IDLE_EXAMPLE, emptyMap())
        assertEquals(listOf(listOf("A"), listOf("Beau", "ti", "ful"), listOf("Day")), result.map { it.chunks })
        assertEquals(listOf("呃", "比优特佛", "得"), result.map { it.chineseHint })
        assertEquals(result, words(InlinePronunciation.IDLE_EXAMPLE))
    }

    @Test fun tokensPreserveAllOriginalTextCaseAndUtf16Offsets() {
        val original = "“A BEAUTIFUL day!”\tWe'll meet.\n😀 U.S. café 中文 4K snake_case"
        assertLossless(original)
        val result = words(original)
        assertEquals(listOf("BEAU", "TI", "FUL"), result.single { it.text == "BEAUTIFUL" }.chunks)
        assertEquals(listOf("We'll"), result.single { it.text == "We'll" }.chunks)
        assertNull(result.single { it.text == "café" }.chineseHint)
    }

    @Test fun dictionaryGuidedReadingBlocksPreserveSpellings() {
        val expected = mapOf("apple" to listOf("ap", "ple"), "happy" to listOf("hap", "py"),
            "banana" to listOf("ba", "na", "na"), "computer" to listOf("com", "pu", "ter"),
            "morning" to listOf("mor", "ning"), "letter" to listOf("let", "ter"))
        expected.forEach { (word, chunks) -> assertEquals(word, chunks, words(word).single().chunks) }
        words("day sheep make").forEach { assertEquals(listOf(it.text), it.chunks) }
    }

    @Test fun unknownAndUnalignableWordsDoNotGetInventedChunks() {
        words("Flibbertigibbet qzxvvv café", emptyMap()).forEach {
            assertEquals(listOf(it.text), it.chunks)
            assertNull(it.chineseHint)
        }
        val mismatch = mapOf("beautiful" to listOf(listOf("AA1", "AA0")))
        assertEquals(listOf("Beautiful"), words("Beautiful", mismatch).single().chunks)
        assertLossless("Beautiful", mismatch)
    }

    @Test fun dictionaryAlternativesAreMarkedAsApproximateInsteadOfSilentlyDropped() {
        words("read record permit").forEach {
            assertTrue(it.text, it.ambiguousPronunciation)
            assertEquals(it.text, it.chunks.joinToString(""))
            assertTrue(it.chineseHint.orEmpty().startsWith("≈"))
        }
        val repeated = mapOf("day" to List(2) { listOf("D", "EY1") })
        assertFalse(words("Day", repeated).single().ambiguousPronunciation)
        assertEquals("得", words("Day", repeated).single().chineseHint)
    }

    @Test fun initialismsDoNotUseLowercasePronounPronunciations() {
        val dict = mapOf("us" to listOf(listOf("AH1", "S")),
            "u.s." to listOf(listOf("Y", "UW2", "EH1", "S")),
            "fbi" to listOf(listOf("EH1", "F", "B", "IY1", "AY1")))
        words("US U.S. FBI", dict).forEach {
            assertEquals(listOf(it.text), it.chunks)
            assertNotNull(it.chineseHint)
            assertNotEquals("阿斯", it.chineseHint)
        }
        assertTrue(words("US", mapOf("us" to dict.getValue("us"))).single().ambiguousPronunciation)
        assertTrue(words("UK", emptyMap()).single().ambiguousPronunciation)
    }

    @Test fun malformedOrExcessiveDictionaryEntriesAreRejected() {
        val cases = listOf(emptyList(), listOf("NO_SUCH_PHONE"), listOf("B", "R"),
            listOf("AH9"), listOf("K1", "AE1", "T"), List(65) { "AH0" })
        cases.forEach { phones ->
            val result = words("test", mapOf("test" to listOf(phones))).single()
            assertEquals(listOf("test"), result.chunks)
            assertNull(result.chineseHint)
        }
        assertNull(words("test", mapOf("test" to List(9) { listOf("T", "EH1", "S", "T") })).single().chineseHint)
        val longWord = "a".repeat(InlinePronunciation.MAX_WORD_LENGTH + 1)
        assertNull(words(longWord, mapOf(longWord to listOf(listOf("AH0")))).single().chineseHint)
    }

    @Test fun commonWholePhoneHintsAreChineseAndDoNotGuessUnknownWords() {
        val expected = mapOf("help" to "赫尔普", "love" to "拉夫", "home" to "侯姆", "need" to "尼德",
            "morning" to "莫宁", "cat" to "凯特", "yes" to "耶斯")
        expected.forEach { (text, hint) ->
            val actual = words(text).single().chineseHint
            assertEquals(text, hint, actual)
            assertTrue(actual!!.all { it in '\u4e00'..'\u9fff' })
        }
        assertNull(words("help", emptyMap()).single().chineseHint)
        // Dictionary-supported codas now retain a clearly approximate Chinese reading.
        assertEquals("西克斯", words("six", mapOf("six" to listOf("S IH1 K S".split(' ')))).single().chineseHint)
    }

    @Test fun reviewedConversationalReadingsRequireExactDictionaryEvidence() {
        assertEquals(listOf("古德", "莫宁", "爱", "艾姆", "法因", "哈喽", "好", "阿儿", "优", "奈斯"),
            words("Good morning I am fine Hello how are you nice").map { it.chineseHint })
        // A configured dictionary without the reviewed reading must not inherit that pronunciation.
        val different = mapOf("fine" to listOf("F IH1 N AH0".split(' '), "F EH1 N".split(' ')))
        assertTrue(words("fine", different).single().ambiguousPronunciation)
        assertTrue(words("fine", different).single().chineseHint.orEmpty().startsWith("≈"))
        assertNotEquals("法因", words("fine", different).single().chineseHint)
        assertNull(words("hello", emptyMap()).single().chineseHint)
    }

    @Test fun longInputIsPreservedAndDictionaryLookupsAreBoundedAndCached() {
        var gets = 0
        val counting = object : Map<String, List<List<String>>> by dictionary {
            override fun get(key: String): List<List<String>>? { gets++; return dictionary[key] }
        }
        val original = "banana ".repeat(5000)
        val result = InlinePronunciation.sentence(original, counting)
        assertEquals(original, result.joinToString("") { it.text })
        assertEquals(InlinePronunciation.MAX_ANALYSED_WORDS, result.count { it.kind == InlinePronunciation.TokenKind.WORD })
        assertTrue(gets <= 2)
        assertEquals(InlinePronunciation.TokenKind.SEPARATOR, result.last().kind)
        assertLossless(original)
    }

    @Test fun characterLimitDoesNotSplitWordsOrSurrogatePairs() {
        val boundaryWord = " ".repeat(2044) + "beautiful"
        val result = InlinePronunciation.sentence(boundaryWord, dictionary)
        assertEquals(boundaryWord, result.joinToString("") { it.text })
        assertTrue(result.none { it.kind == InlinePronunciation.TokenKind.WORD })
        assertLossless(" ".repeat(2047) + "😀banana")
        assertLossless(" ".repeat(2046) + "😀banana")
        assertLossless("")
    }

    private fun assertLossless(text: String, dict: Map<String, List<List<String>>> = dictionary) {
        val result = InlinePronunciation.sentence(text, dict)
        assertEquals(text, result.joinToString("") { it.text })
        var cursor = 0
        result.forEach {
            assertEquals(cursor, it.start)
            assertEquals(text.substring(it.start, it.endExclusive), it.text)
            assertEquals(it.text, it.chunks.joinToString(""))
            assertFalse(it.text.firstOrNull()?.isLowSurrogate() == true)
            assertFalse(it.text.lastOrNull()?.isHighSurrogate() == true)
            cursor = it.endExclusive
        }
        assertEquals(text.length, cursor)
    }

    companion object {
        private val dictionary by lazy {
            val file = sequenceOf("src/learning/assets/learning/cmudict.dict", "app/src/learning/assets/learning/cmudict.dict")
                .map(::File).first { it.isFile }
            val wanted = setOf("a", "beautiful", "day", "apple", "happy", "banana", "computer", "morning", "letter",
                "read", "record", "permit", "good", "fine", "nice", "sheep", "make", "help", "love", "home", "need", "cat", "yes",
                "i", "am", "hello", "how", "are", "you", "the", "weather", "was", "today", "we'll",
                "see", "tomorrow", "like", "to", "learn", "english", "thank", "for", "your", "i'm", "really")
            val result = linkedMapOf<String, MutableList<List<String>>>()
            file.useLines { lines -> lines.forEach { line ->
                val fields = line.substringBefore('#').trim().split(Regex("\\s+"))
                val word = fields.first().substringBefore('(')
                if (word in wanted) result.getOrPut(word) { arrayListOf() }.add(fields.drop(1))
            } }
            result
        }
    }
}
