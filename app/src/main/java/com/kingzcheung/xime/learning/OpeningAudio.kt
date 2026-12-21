package com.kingzcheung.xime.learning

/** Confined to the native synthesis worker. Only the opening and one short continuation
 * of the current editor may survive a refresh. Never write speech or text to disk. */
internal class OpeningAudio<T> {
    private val clips = LinkedHashMap<Pair<String,Float>,T>(3,.75f,true)
    fun read(part: String, speed: Float) = clips[part to speed]
    fun store(part: String, speed: Float, value: T) {
        if (part.length > 64) return
        clips[part to speed] = value
        if (clips.size > 2) clips.remove(clips.keys.first())
    }
    fun clear() = clips.clear()
}