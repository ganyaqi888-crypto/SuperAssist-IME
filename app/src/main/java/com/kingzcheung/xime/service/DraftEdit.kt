package com.kingzcheung.xime.service

/** A rewrite or its inverse only applies to this exact editor, range and complete source. */
internal data class DraftEdit(val text: String, val start: Int, val end: Int, val replacement: String) {
    fun valid(now: String?, complete: Boolean, sameEditor: Boolean): Boolean =
        complete && sameEditor && text == now && start >= 0 && end > start && end <= text.length &&
            replacement.isNotBlank() && replacement.length <= 48_000 && text.length <= 240_000 &&
            !text[start].isLowSurrogate() && !text[end - 1].isHighSurrogate()

    fun inverse() = DraftEdit(text.replaceRange(start, end, replacement), start,
        start + replacement.length, text.substring(start, end))
}
