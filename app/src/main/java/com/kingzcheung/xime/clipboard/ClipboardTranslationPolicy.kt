package com.kingzcheung.xime.clipboard

/** Pure text policy; never reads the system clipboard or sends a network request. */
internal object ClipboardTranslationPolicy {
    private val urlOnly = Regex("(?i)(?:https?://|www\\.)\\S+")
    fun eligible(text: String): Boolean {
        if (text.isBlank() || text.length > 12_000 || urlOnly.matches(text.trim())) return false
        return text.codePoints().anyMatch { code ->
            Character.isLetter(code) && Character.UnicodeScript.of(code) !in setOf(
                Character.UnicodeScript.HAN, Character.UnicodeScript.COMMON, Character.UnicodeScript.INHERITED)
        }
    }

    /** Preserve every character and surrogate pair; prefer paragraph/sentence/word boundaries. */
    fun chunks(text: String, limit: Int = 1800): List<String> {
        require(limit >= 2)
        val result = mutableListOf<String>()
        var start = 0
        while (start < text.length) {
            var end = minOf(start + limit, text.length)
            if (end < text.length) {
                if (text[end - 1].isHighSurrogate() && text[end].isLowSurrogate()) end--
                val boundary = (end - 1 downTo start + limit / 2).firstOrNull {
                    text[it].isWhitespace() || text[it] in ".!?。！？"
                }
                if (boundary != null) end = boundary + 1
            }
            result += text.substring(start, end)
            start = end
        }
        return result
    }
}
