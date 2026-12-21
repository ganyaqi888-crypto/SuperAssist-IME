package com.kingzcheung.xime.learning

import java.io.File
import org.junit.Assert.*
import org.junit.Test

class PhoneHintsTest {
    private val dictionary by lazy {
        val file = sequenceOf("src/learning/assets/learning/cmudict.dict", "app/src/learning/assets/learning/cmudict.dict")
            .map(::File).first { it.isFile }
        file.readLines().map { it.substringBefore('#').trim().split(Regex("\\s+")) }
            .filter { it.size > 1 }.groupBy({ it.first().substringBefore('(') }, { it.drop(1) })
    }
    @Test fun everyDictionaryPhoneHasAnApproximation() {
        dictionary.values.flatten().forEach { phones ->
            assertNotNull(phones.toString(), PhoneHints.approximate(phones, emptyMap()))
        }
    }
    @Test fun fullSentencesHaveHintsAndElectricityHasReadingColors() {
        listOf("There is electricity now.", "Please confirm the delivery schedule.",
            "The international customer requested additional information.",
            "We're preparing your documents and we'll contact you tomorrow.").forEach { text ->
            val result = InlinePronunciation.sentence(text, dictionary)
            assertEquals(text, result.joinToString("") { it.text })
            result.filter { it.kind == InlinePronunciation.TokenKind.WORD }.forEach {
                assertFalse("Missing: ${it.text}", it.chineseHint.isNullOrBlank())
                assertEquals(it.text, it.chunks.joinToString(""))
            }
        }
        val electricity = InlinePronunciation.sentence("electricity", dictionary).single()
        assertTrue(electricity.chunks.toString(), electricity.chunks.size > 1)
    }
    @Test fun malformedPhonesAreNotFabricated() {
        assertNull(PhoneHints.approximate(listOf("BAD_PHONE"), emptyMap()))
        assertNull(PhoneHints.approximate(emptyList(), emptyMap()))
    }
    @Test fun dictionaryWordCoverageIsMeasuredAcrossTheFullLexicon() {
        val eligible = dictionary.keys.filter { it.matches(Regex("[a-z]+")) && it.length <= 30 }
        var covered = 0
        var colored = 0
        for (word in eligible) {
            val result = InlinePronunciation.sentence(word, dictionary).single()
            assertEquals(word, result.chunks.joinToString(""))
            if (!result.chineseHint.isNullOrBlank()) covered++
            if (result.chunks.size > 1) colored++
        }
        println("CMU coverage: $covered / ${eligible.size}; multi-group: $colored")
        assertTrue("$covered / ${eligible.size}", covered.toDouble() / eligible.size > .99)
    }
}
