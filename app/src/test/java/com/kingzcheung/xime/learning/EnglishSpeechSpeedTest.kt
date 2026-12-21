package com.kingzcheung.xime.learning

import org.junit.Assert.*
import org.junit.Test

class EnglishSpeechSpeedTest {
    @Test fun unknownAndMissingPreferencesUseNormal() {
        listOf(null, "", "NaN", "-3", "2", "obsolete").forEach {
            assertEquals(EnglishSpeechSpeed.NORMAL, EnglishSpeechSpeed.fromId(it))
        }
    }
    @Test fun persistedChoicesRecoverAndSlowThreeTimesIsOneThird() {
        EnglishSpeechSpeed.entries.forEach { assertEquals(it, EnglishSpeechSpeed.fromId(it.id)) }
        assertEquals(.5f, EnglishSpeechSpeed.SLOW.multiplier, .00001f)
        assertEquals(3f, 1f / EnglishSpeechSpeed.SLOWEST.multiplier, .00001f)
        assertTrue(EnglishSpeechSpeed.entries.all { it.multiplier > 0f && it.multiplier <= 1f })
    }
}
