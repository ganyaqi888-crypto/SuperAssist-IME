package com.kingzcheung.xime.learning

import org.junit.Assert.assertEquals
import org.junit.Test

class HabitSyncJobTest {
    @Test fun editsAndRestartsObeyTheElapsedTimeGate() {
        val min = HabitTiming.MIN_INTERVAL
        assertEquals(0L, HabitTiming.waitMillis(0, -1, 0, min))
        assertEquals(18_000L, HabitTiming.waitMillis(13_000, 1_000, 0, min))
        assertEquals(0L, HabitTiming.waitMillis(31_000, 1_000, 0, min))
        assertEquals(0L, HabitTiming.waitMillis(50, 200_000, 6, min))
        assertEquals(0L, HabitTiming.waitMillis(1_001, 1_000, 6, 0))
    }

    @Test fun consecutiveFailuresBackOffWithALimit() {
        assertEquals(30_000L, HabitTiming.retry(1))
        assertEquals(60_000L, HabitTiming.retry(2))
        assertEquals(120_000L, HabitTiming.retry(3))
        assertEquals(960_000L, HabitTiming.retry(99))
        assertEquals(119_999L, HabitTiming.waitMillis(1_001, 1_000, 3, 5_000))
    }
}
