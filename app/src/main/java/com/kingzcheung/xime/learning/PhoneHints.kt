package com.kingzcheung.xime.learning

/** Chinese memory aid derived from dictionary phones, never inferred from English spelling.
 * Mandarin cannot express English codas/stress faithfully: these are approximations for listening support.
 */
object PhoneHints {
    private val sounds = mapOf(
        "AA" to "阿", "AE" to "艾", "AH" to "阿", "AO" to "奥", "AW" to "奥", "AY" to "爱",
        "EH" to "诶", "ER" to "儿", "EY" to "诶", "IH" to "伊", "IY" to "伊", "OW" to "欧",
        "OY" to "奥伊", "UH" to "乌", "UW" to "乌",
        "B" to "布", "CH" to "吃", "D" to "德", "DH" to "泽", "F" to "夫", "G" to "格",
        "HH" to "赫", "JH" to "吉", "K" to "克", "L" to "尔", "M" to "姆", "N" to "恩",
        "NG" to "昂", "P" to "普", "R" to "尔", "S" to "斯", "SH" to "什", "T" to "特",
        "TH" to "思", "V" to "夫", "W" to "乌", "Y" to "伊", "Z" to "兹", "ZH" to "日"
    )

    fun approximate(phones: List<String>, reviewed: Map<String, String>): String? {
        if (phones.isEmpty() || phones.size > 64) return null
        val bare = phones.map { it.trimEnd('0', '1', '2') }
        if (bare.any { it !in sounds }) return null
        val output = StringBuilder()
        var position = 0
        while (position < phones.size) {
            var consumed = 0
            // Prefer reviewed multi-phone units; an unsupported unit never drops the entire word.
            for (size in minOf(5, phones.size - position) downTo 1) {
                val exact = phones.subList(position, position + size).joinToString(" ") {
                    if (it == "AH0" || it == "ER0") it else it.trimEnd('0', '1', '2')
                }
                val normalized = bare.subList(position, position + size).joinToString(" ")
                val hint = reviewed[exact] ?: reviewed[normalized] ?: continue
                output.append(hint); consumed = size; break
            }
            if (consumed == 0) {
                output.append(if (phones[position] == "AH0") "呃" else sounds.getValue(bare[position]))
                consumed = 1
            }
            position += consumed
        }
        return output.toString()
    }
}
