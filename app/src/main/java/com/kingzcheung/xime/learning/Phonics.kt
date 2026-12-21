package com.kingzcheung.xime.learning

import java.util.Locale

/** Conservative dictionary-guided grapheme alignment, not guessed syllabification. */
object Phonics {
    data class Unit(val letters: String, val sound: String, val kind: String)
    data class Entry(val word: String, val pronunciations: List<String>, val units: List<Unit>)
    private val ipa = mapOf("AA" to "ɑ", "AE" to "æ", "AH" to "ʌ", "AO" to "ɔ", "AW" to "aʊ", "AY" to "aɪ",
        "EH" to "ɛ", "ER" to "ɝ", "EY" to "eɪ", "IH" to "ɪ", "IY" to "iː", "OW" to "oʊ", "OY" to "ɔɪ", "UH" to "ʊ", "UW" to "uː",
        "B" to "b", "CH" to "tʃ", "D" to "d", "DH" to "ð", "F" to "f", "G" to "ɡ", "HH" to "h", "JH" to "dʒ", "K" to "k", "L" to "l",
        "M" to "m", "N" to "n", "NG" to "ŋ", "P" to "p", "R" to "ɹ", "S" to "s", "SH" to "ʃ", "T" to "t", "TH" to "θ", "V" to "v", "W" to "w", "Y" to "j", "Z" to "z", "ZH" to "ʒ")
    fun sounds(phones: List<String>) = phones.joinToString("") { p ->
        when (p) { "AH0" -> "ə"; "ER0" -> "ɚ"; else -> ipa[p.trimEnd('0','1','2')] ?: "?" }
    }
    private val rules = mapOf(
        "a" to "AE|EY|AH|AA|AO", "e" to "EH|IY|AH|IH", "i" to "IH|AY|IY|AH", "o" to "AA|AO|OW|AH|UW", "u" to "AH|UW|UH|Y UW", "y" to "Y|IY|AY|IH",
        "b" to "B", "c" to "K|S", "d" to "D", "f" to "F", "g" to "G|JH", "h" to "HH", "j" to "JH", "k" to "K", "l" to "L", "m" to "M", "n" to "N", "p" to "P", "q" to "K", "r" to "R", "s" to "S|Z", "t" to "T", "v" to "V", "w" to "W", "x" to "K S|G Z", "z" to "Z",
        "sh" to "SH", "ch" to "CH|K|SH", "th" to "TH|DH", "ph" to "F", "wh" to "W|HH", "ng" to "NG", "ck" to "K", "qu" to "K W", "tch" to "CH", "dge" to "JH",
        "ai" to "EY", "ay" to "EY", "ee" to "IY", "ea" to "IY|EH|EY", "oa" to "OW", "ow" to "OW|AW", "oo" to "UW|UH", "ou" to "AW|AH|UW|OW", "oi" to "OY", "oy" to "OY", "au" to "AO", "aw" to "AO", "igh" to "AY", "ie" to "AY|IY", "ue" to "UW", "ew" to "UW|Y UW",
        "ar" to "AA R", "or" to "AO R|ER", "er" to "ER", "ir" to "ER", "ur" to "ER", "air" to "EH R", "ear" to "IH R|EH R|ER", "tion" to "SH AH N", "sion" to "ZH AH N|SH AH N", "le" to "AH L", "ed" to "D|T|IH D", "es" to "IH Z|AH Z", "kn" to "N", "wr" to "R"
    ).flatMap { (letters, choices) -> choices.split('|').map { letters to it.split(' ') } } +
        "bcdfgklmnprstz".map { c -> "$c$c" to listOf(rulesSingle(c)) }
    private fun rulesSingle(c: Char) = when(c) { 'c','k' -> "K"; else -> c.uppercaseChar().toString() }
    private val rankedRules = rules.sortedByDescending { it.first.length }

    fun align(word: String, phones: List<String>): List<Unit> {
        if (!word.matches(Regex("[a-z]+")) || word.length > 30 || phones.isEmpty()) return emptyList()
        val bare = phones.map { it.trimEnd('0','1','2') }
        val memo = HashMap<Pair<Int,Int>, List<Unit>?>()
        fun solve(i: Int, j: Int): List<Unit>? {
            if (i == word.length) return if (j == phones.size) emptyList() else null
            val key = i to j
            if (memo.containsKey(key)) return memo[key]
            for ((letters, expected) in rankedRules) {
                if (!word.startsWith(letters, i) || bare.drop(j).take(expected.size) != expected) continue
                if (letters == "le" && i + 2 != word.length) continue
                val tail = solve(i + letters.length, j + expected.size) ?: continue
                val category = if (expected.any { it in setOf("AA","AE","AH","AO","AW","AY","EH","ER","EY","IH","IY","OW","OY","UH","UW") }) "元音组合" else "辅音组合"
                return (listOf(Unit(letters, sounds(phones.drop(j).take(expected.size)), category)) + tail).also { memo[key] = it }
            }
            if (i == word.lastIndex && word[i] == 'e' && j == phones.size) return listOf(Unit("e", "不发音", "静音字母")).also { memo[key] = it }
            memo[key] = null
            return null
        }
        return solve(0,0).orEmpty()
    }
    fun words(sentence: String) = Regex("[A-Za-z]+(?:['’][A-Za-z]+)?").findAll(sentence).map { it.value.lowercase(Locale.US).replace('’','\'') }.distinct().take(40).toList()
    fun entry(word: String, dictionary: Map<String,List<List<String>>>): Entry {
        val pronunciations = dictionary[word].orEmpty()
        return Entry(word, pronunciations.map { sounds(it) }, pronunciations.firstOrNull()?.let { align(word,it) }.orEmpty())
    }
}
