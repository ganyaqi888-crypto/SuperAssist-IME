package com.kingzcheung.xime.learning

import java.util.Locale

/** Offline dictionary-guided reading blocks. Chinese hints are approximate, not phonetic notation. */
object InlinePronunciation {
    const val IDLE_EXAMPLE = "A Beautiful Day"
    const val MAX_ANALYSED_CHARACTERS = 2048
    const val MAX_ANALYSED_WORDS = 64
    const val MAX_WORD_LENGTH = 30
    enum class TokenKind { WORD, SEPARATOR }
    data class Word(val text: String, val chunks: List<String>, val chineseHint: String?,
        val start: Int, val endExclusive: Int, val kind: TokenKind,
        val ambiguousPronunciation: Boolean = false)

    private val tokens = Regex("(?:[A-Za-z]\\.){2,}|[\\p{L}\\p{N}_]+(?:['’][\\p{L}\\p{N}_]+)*")
    private val latinWord = Regex("[a-z]+")
    private val vowels = setOf("AA", "AE", "AH", "AO", "AW", "AY", "EH", "ER", "EY", "IH", "IY", "OW", "OY", "UH", "UW")
    private val consonants = setOf("B", "CH", "D", "DH", "F", "G", "HH", "JH", "K", "L", "M", "N", "NG", "P", "R", "S", "SH", "T", "TH", "V", "W", "Y", "Z", "ZH")
    // These three entries are copied from the bundled CMU dictionary, not inferred from spelling.
    private val sample = mapOf("a" to listOf(listOf("AH0")),
        "beautiful" to listOf("B Y UW1 T AH0 F AH0 L".split(' ')), "day" to listOf(listOf("D", "EY1")))
    // Common conversational readings only. Each must occur verbatim in the supplied dictionary;
    // names/initialisms such as Fine/Nice/AM can otherwise make these everyday words look ambiguous.
    // Semantic heteronyms (read, lead, live, bass, bow, wind...) are deliberately absent.
    private val conversationalReadings = mapOf(
        "good" to "G UH1 D", "fine" to "F AY1 N", "nice" to "N AY1 S", "hello" to "HH AH0 L OW1",
        "am" to "AE1 M", "are" to "AA1 R",
        "the" to "DH AH0", "is" to "IH1 Z", "it" to "IH1 T", "in" to "IH1 N",
        "and" to "AE1 N D", "can" to "K AE1 N", "did" to "D IH1 D", "does" to "D AH1 Z",
        "has" to "HH AE1 Z", "for" to "F AO1 R", "that" to "DH AE1 T", "this" to "DH IH1 S",
        "to" to "T UW1", "today" to "T AH0 D EY1", "tomorrow" to "T AH0 M AA1 R OW2",
        "english" to "IH1 NG G L IH0 SH", "really" to "R IY1 L IY0", "want" to "W AA1 N T",
        "was" to "W AA1 Z", "will" to "W IH1 L", "with" to "W IH1 DH", "your" to "Y AO1 R",
        "what" to "W AH1 T", "when" to "W EH1 N", "where" to "W EH1 R", "why" to "W AY1",
        "we'll" to "W IY1 L", "i'm" to "AY1 M", "don't" to "D OW1 N T",
        "yesterday" to "Y EH1 S T ER0 D EY2", "our" to "AW1 ER0", "on" to "AA1 N"
    ).mapValues { it.value.split(' ') }
    private val onsetSounds = setOf("pl", "bl", "kl", "ɡl", "fl", "sl", "pɹ", "bɹ", "tɹ", "dɹ", "kɹ", "ɡɹ", "fɹ", "θɹ",
        "kw", "tw", "dw", "sw", "sp", "st", "sk", "sm", "sn", "spl", "spɹ", "stɹ", "skɹ", "skw")
    private val phoneOnsets = setOf("P L", "B L", "K L", "G L", "F L", "S L", "P R", "B R", "T R", "D R", "K R", "G R", "F R", "TH R",
        "K W", "T W", "D W", "S W", "S P", "S T", "S K", "S M", "S N", "S P L", "S P R", "S T R", "S K R", "S K W", "P Y", "B Y", "K Y", "F Y", "M Y", "V Y")

    /** Offsets use UTF-16. Even over the analysis limit, concatenating text returns the entire input. */
    fun sentence(text: String, dictionary: Map<String, List<List<String>>>): List<Word> {
        if (text.isEmpty()) return emptyList()
        val result = ArrayList<Word>()
        var limit = minOf(text.length, MAX_ANALYSED_CHARACTERS)
        if (limit < text.length && limit > 0 && text[limit - 1].isHighSurrogate()) limit--
        var cursor = 0
        var count = 0
        val cache = HashMap<String, Word>()
        fun literal(start: Int, end: Int) {
            if (start < end) text.substring(start, end).let { result += Word(it, listOf(it), null, start, end, TokenKind.SEPARATOR) }
        }
        for (match in tokens.findAll(text.substring(0, limit))) {
            val start = match.range.first
            val end = match.range.last + 1
            if (count >= MAX_ANALYSED_WORDS || (end == limit && limit < text.length &&
                    (text[limit].isLetterOrDigit() || text[limit] in "_'’"))) break
            literal(cursor, start)
            val word = cache.getOrPut(match.value) { analyze(match.value, dictionary) }
            result += word.copy(start = start, endExclusive = end)
            cursor = end
            count++
        }
        literal(cursor, text.length)
        return result
    }

    private fun analyze(text: String, dictionary: Map<String, List<List<String>>>): Word {
        fun plain(ambiguous: Boolean = false) = Word(text, listOf(text), null, 0, text.length, TokenKind.WORD, ambiguous)
        if (text.length > MAX_WORD_LENGTH || text.any { it.isDigit() || it == '_' }) return plain()
        var key = text.lowercase(Locale.US).replace('’', '\'')
        // A capitalized initialism must not silently acquire a lowercase word's pronunciation (US/us).
        if (text.length in 2..3 && text.all { it in 'A'..'Z' }) {
            val dotted = text.lowercase(Locale.US).map { "$it." }.joinToString("")
            if (dictionary.containsKey(dotted)) key = dotted
            else if (text in setOf("US", "UK", "UN", "AI", "IT", "ID", "PC")) return plain(true)
        }
        val entries = (dictionary[key] ?: sample[key]).orEmpty()
        if (entries.isEmpty() || entries.size > 8 || entries.any { !valid(it) }) return plain()
        // The example uses the ordinary reduced article, not the letter name A.
        val article = if (key == "a") entries.firstOrNull { it == listOf("AH0") } else null
        val preferred = article ?: conversationalReadings[key]?.takeIf { it in entries }
        val selected = preferred ?: entries.first()
        val distinct = entries.distinct()
        val ambiguous = preferred == null && distinct.size > 1
        val chunks = readingChunks(text, key, selected)
        val hint = chineseHint(selected)
        return Word(text, chunks, hint?.let { if (ambiguous) "≈$it" else it }, 0, text.length, TokenKind.WORD, ambiguous)
    }

    private fun valid(phones: List<String>) = phones.size in 1..64 && phones.any { bare(it) in vowels } &&
        phones.all { it in consonants || (it.matches(Regex("[A-Z]+[012]?")) && bare(it) in vowels) }
    private fun bare(phone: String) = phone.trimEnd('0', '1', '2')

    private fun readingChunks(text: String, key: String, phones: List<String>): List<String> {
        val nuclei = phones.filter { bare(it) in vowels }
        if (nuclei.size <= 1 || !latinWord.matches(key)) return listOf(text)
        if (key == "beautiful" && phones == sample.getValue("beautiful").first())
            return listOf(text.substring(0, 4), text.substring(4, 6), text.substring(6))
        val aligned = Phonics.align(key, phones)
        if (aligned.isEmpty() || aligned.joinToString("") { it.letters } != key) return listOf(text)
        val vowelUnits = aligned.indices.filter { aligned[it].kind == "元音组合" }
        if (vowelUnits.size != nuclei.size) {
            var offset = 0
            return aligned.map { unit -> text.substring(offset, offset + unit.letters.length).also { offset += unit.letters.length } }
        }
        val starts = IntArray(aligned.size)
        for (i in 1 until aligned.size) starts[i] = starts[i - 1] + aligned[i - 1].letters.length
        val cuts = ArrayList<Int>()
        for (n in 1 until vowelUnits.size) {
            val previous = vowelUnits[n - 1]
            val next = vowelUnits[n]
            var onset = next
            val shortStressed = nuclei[n - 1].endsWith('1') && bare(nuclei[n - 1]) in setOf("AE", "EH", "IH", "AH", "UH")
            if (next > previous + 1 && aligned[next - 1].kind != "静音字母" && aligned[next - 1].sound != "ŋ") {
                onset = next - 1
                if (!shortStressed) for (candidate in (previous + 1) until onset) {
                    if (aligned.subList(candidate, next).joinToString("") { it.sound } in onsetSounds) {
                        onset = candidate; break
                    }
                }
            }
            var cut = starts[onset]
            val letters = aligned[onset].letters
            // A doubled spelling straddles the reading boundary: hap-py, ap-ple, let-ter.
            if (onset < next && letters.length == 2 && letters[0] == letters[1]) cut++
            if (cut <= 0 || cut >= text.length || (cuts.isNotEmpty() && cut <= cuts.last())) return listOf(text)
            cuts += cut
        }
        val boundaries = listOf(0) + cuts + text.length
        return boundaries.zipWithNext { a, b -> text.substring(a, b) }
    }

    // Reviewed whole-pronunciation approximations: deliberately no general coda-to-extra-vowel rule.
    // These apply only after a dictionary reading has been checked; heteronyms still remain unhinted.
    private val wholeHints = mapOf(
        "DH AH" to "德", "IH Z" to "伊兹", "IH T" to "伊特", "IH N" to "因",
        "AE N D" to "安德", "K AE N" to "坎", "K AE N T" to "坎特", "K UH D" to "库德",
        "D IH D" to "迪德", "D AH Z" to "达兹", "HH AE Z" to "海兹", "F AO R" to "佛尔",
        "DH AE T" to "泽特", "DH IH S" to "泽斯", "DH IY Z" to "迪兹", "DH OW Z" to "兜兹",
        "DH EY" to "贼", "W AA Z" to "沃兹", "W ER" to "沃尔", "W IH L" to "威尔",
        "W IH DH" to "威兹", "W UH D" to "伍德", "SH UH D" to "舒德",
        "T AH D EY" to "特得", "T AH M AA R OW" to "特马柔", "Y EH S T ER D EY" to "耶斯特得",
        "W EH DH ER" to "韦泽儿", "L ER N" to "勒恩", "L ER N IH NG" to "勒宁",
        "IH NG G L IH SH" to "英格利什", "R IY L IY" to "瑞利", "V EH R IY" to "韦瑞",
        "M IY T" to "米特", "W AA N T" to "旺特", "N AA T" to "纳特", "N OW" to "诺",
        "W AH T" to "沃特", "W EH N" to "温", "W EH R" to "韦尔", "W AY" to "歪",
        "W IY L" to "威尔", "AY M" to "艾姆", "D OW N T" to "东特", "W EH L" to "韦尔",
        "AW ER" to "奥尔", "Y AO R" to "约尔", "AH V" to "阿夫", "AA N" to "昂",
        "AE T" to "艾特", "B AH T" to "巴特", "M AY" to "麦",
        "TH AE NG K" to "桑克", "TH AE NG K S" to "桑克斯",
        "G UH D" to "古德", "HH EH L P" to "赫尔普", "F AY N" to "法因", "L AH V" to "拉夫",
        "N AY S" to "奈斯", "M AO R N IH NG" to "莫宁", "K AE T" to "凯特", "D AO G" to "多格",
        "AE M" to "艾姆", "AA R" to "阿儿", "HH AW" to "好",
        "HH OW M" to "侯姆", "N IY D" to "尼德", "L AY K" to "莱克", "HH AE V" to "海夫",
        "T AY M" to "泰姆", "S EH N D" to "森德", "F AY L" to "法尔", "P L IY Z" to "普利兹",
        "P R AY S" to "普赖斯", "F R EH N D" to "弗伦德", "Y EH S" to "耶斯", "W ER K" to "沃克",
        "W ER L D" to "沃尔德", "W AO T ER" to "沃特儿", "W EH L K AH M" to "韦尔卡姆",
        "K AH S T AH M ER" to "卡斯特默", "V IH D IY OW" to "维迪欧", "F OW T OW" to "佛托",
        "S AA R IY" to "萨瑞", "K AH M P Y UW T ER" to "科姆皮优特儿", "HH AE P IY" to "海皮",
        "L EH T ER" to "莱特儿", "AE P AH L" to "艾普尔", "B AH N AE N AH" to "伯纳讷"
    )

    private val hintSyllables = mapOf(
        "AH0" to "呃", "AH" to "阿", "AA" to "阿", "AE" to "艾", "AO" to "奥", "AW" to "奥", "AY" to "爱",
        "EH" to "诶", "ER" to "儿", "ER0" to "儿", "EY" to "诶", "IH" to "伊", "IY" to "伊", "OW" to "欧", "UW" to "乌", "UH" to "乌",
        "B Y UW" to "比优", "D EY" to "得", "T AH0" to "特", "F AH0 L" to "佛",
        "B IY" to "比", "B IH" to "比", "B AH0" to "伯", "B AA" to "巴", "B EY" to "贝", "B AE" to "贝", "B UW" to "布",
        "P IY" to "皮", "P IH" to "皮", "P AH0" to "珀", "P AA" to "帕", "P EY" to "佩", "P UW" to "普", "P AH0 L" to "普尔",
        "M IY" to "米", "M IH" to "米", "M AH0" to "默", "M AA" to "妈", "M EY" to "梅", "M UW" to "穆", "M AO R" to "莫尔",
        "F IY" to "菲", "F IH" to "菲", "F AH0" to "佛", "F AA" to "法", "F EY" to "菲", "F UW" to "夫",
        "D IY" to "迪", "D IH" to "迪", "D AH0" to "德", "D AA" to "达", "D UW" to "都", "D OW" to "兜",
        "T IY" to "提", "T IH" to "提", "T AA" to "塔", "T EY" to "忒", "T UW" to "图", "T ER0" to "特儿",
        "N IY" to "尼", "N IH" to "尼", "N AH0" to "讷", "N AA" to "纳", "N AE" to "纳", "N EY" to "内", "N UW" to "努", "N OW" to "诺", "N IH NG" to "宁",
        "L IY" to "利", "L IH" to "利", "L AH0" to "勒", "L AA" to "拉", "L EY" to "雷", "L UW" to "卢", "L OW" to "喽",
        "G IY" to "吉", "G AH0" to "格", "G AA" to "嘎", "G EY" to "给", "G UW" to "古", "G OW" to "勾",
        "K IY" to "基", "K AH0" to "克", "K AA" to "卡", "K EY" to "凯", "K UW" to "库", "K OW" to "寇",
        "HH IY" to "希", "HH AH0" to "哈", "HH AA" to "哈", "HH EY" to "嘿", "HH UW" to "呼", "HH OW" to "侯",
        "S IY" to "西", "S IH" to "西", "S AH0" to "瑟", "S AA" to "萨", "S EY" to "塞", "S UW" to "苏", "S OW" to "搜",
        "R IY" to "瑞", "R AH0" to "若", "R AA" to "拉", "R EY" to "瑞", "R UW" to "如",
        "W IY" to "威", "W EY" to "维", "W AH0" to "沃", "W AO" to "沃", "W AA" to "瓦", "W UW" to "乌",
        "Y UW" to "优", "Y IY" to "伊", "Y EH" to "耶", "SH IY" to "希", "CH IY" to "奇", "JH IY" to "吉"
    )

    private fun chineseHint(phones: List<String>): String? {
        wholeHints[phones.joinToString(" ") { bare(it) }]?.let { return it }
        val nuclei = phones.indices.filter { bare(phones[it]) in vowels }
        if (nuclei.size > 10) return null
        val starts = arrayListOf(0)
        for (i in 1 until nuclei.size) {
            val previous = nuclei[i - 1]
            val next = nuclei[i]
            var onset = next
            if (next > previous + 1 && bare(phones[next - 1]) != "NG") {
                onset = next - 1
                for (candidate in (previous + 1) until onset) {
                    if (phones.subList(candidate, next).joinToString(" ") { bare(it) } in phoneOnsets) {
                        onset = candidate; break
                    }
                }
            }
            starts += onset
        }
        val boundaries = starts + phones.size
        val pieces = ArrayList<String>()
        for ((a, b) in boundaries.zipWithNext()) {
            val key = phones.subList(a, b).joinToString(" ") { if (it == "AH0" || it == "ER0") it else bare(it) }
            pieces += hintSyllables[key] ?: PhoneHints.approximate(phones.subList(a, b), hintSyllables) ?: return null
        }
        return pieces.joinToString("").takeIf { it.length <= 32 }
    }
}
