package com.kingzcheung.xime.learning

/** A complete editor snapshot, never a surrounding-text fragment. No persistent text history. */
data class LearningText(
    val raw: String, val selectionStart: Int, val selectionEnd: Int,
    val composingStart: Int, val composingEnd: Int, val candidate: String,
    val code: String, val session: Long,
) {
    fun source(): String? {
        if (raw.length > MessageTranslation.MAX_SOURCE || selectionStart !in 0..raw.length || selectionEnd !in 0..raw.length) return null
        val value = if (candidate.isNotBlank()) {
            if (composingStart !in 0..raw.length || composingEnd !in composingStart..raw.length) return null
            raw.replaceRange(composingStart, composingEnd, candidate)
        } else raw
        return value.trim().takeIf { it.isNotEmpty() && it.length <= MessageTranslation.MAX_SOURCE && it.any { c -> c in 'a'..'z' || c in 'A'..'Z' || c in '\u3400'..'\u9fff' } }
    }
}
