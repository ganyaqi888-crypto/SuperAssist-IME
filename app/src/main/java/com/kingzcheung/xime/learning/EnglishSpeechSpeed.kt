package com.kingzcheung.xime.learning

/** Persist stable IDs, not locale labels or unchecked floating-point values. */
enum class EnglishSpeechSpeed(val id: String, val label: String, val multiplier: Float) {
    NORMAL("normal", "正常 · 1×", 1f),
    SLOW("slow2", "慢 2 倍 · 0.5×", .5f),
    SLOWEST("slow3", "慢 3 倍 · 0.33×", 1f / 3f);

    companion object {
        const val KEY = "english_learning_speech_speed"
        fun fromId(id: String?) = entries.firstOrNull { it.id == id } ?: NORMAL
    }
}
