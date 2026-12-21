package com.kingzcheung.xime.learning

import org.junit.Assert.*
import org.junit.Test

class OpeningAudioTest {
    @Test fun keepOpeningAndContinuationUntilSpeedOrEditorChanges() {
        val cache = OpeningAudio<Int>()
        val parts = MessageTranslation.audioParts("Scheduled delivery? Tomorrow").toList()
        assertEquals(listOf("Scheduled delivery?", "Tomorrow"),parts)
        for (i in parts.indices) cache.store(parts[i],1f,i)
        assertEquals(0, cache.read(parts[0],1f))
        assertNull(cache.read(parts[0],0.8f))
        cache.store("other",1f,2)
        assertNull(cache.read(parts[1],1f))
        assertEquals(0,cache.read(parts[0],1f))
        cache.clear()
        assertNull(cache.read(parts[0],1f))
    }
    @Test fun tenThousandSegmentsRemainBoundedAndOrdered() {
        val cache = OpeningAudio<Int>()
        val parts = MessageTranslation.audioParts((1..10000).joinToString(" ") { "Sentence $it." })
        var count = 0
        for (part in parts) {
            count++
            assertEquals("Sentence $count.",part)
            cache.store(part,1f,count)
            assertNull(cache.read("Sentence " + (count-2) + ".",1f))
        }
        assertEquals(10000,count)
    }
}