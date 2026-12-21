package com.kingzcheung.xime.clipboard

import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.async
import kotlinx.coroutines.awaitCancellation
import kotlinx.coroutines.cancelAndJoin
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlinx.coroutines.test.advanceTimeBy
import kotlinx.coroutines.test.runCurrent
import kotlinx.coroutines.test.runTest
import org.junit.Assert.*
import org.junit.Test

@OptIn(kotlinx.coroutines.ExperimentalCoroutinesApi::class)
class ClipboardTranslationEngineTest {
    @Test fun entireRecordTimesOutAndCoolsDownWithoutCachingPartialOutput() = runTest {
        val engine = ClipboardTranslationEngine(now = { testScheduler.currentTime })
        val source = "a".repeat(3600)
        var calls = 0
        val first = runCatching {
            engine.translate(source, { true }) { calls++; delay(40_000); "译文" }
        }
        assertTrue(first.exceptionOrNull() is IllegalStateException)
        assertEquals(60_000L, testScheduler.currentTime)
        assertEquals(2, calls)
        assertTrue(runCatching { engine.translate(source, { true }) { calls++; "错误" } }.isFailure)
        assertEquals(2, calls)
        advanceTimeBy(60_000)
        assertEquals("重新翻译\n重新翻译", engine.translate(source, { true }) { calls++; "重新翻译" })
        assertEquals(4, calls)
    }

    @Test fun callerCancellationReleasesQueueAndDoesNotCreateFailureCooldown() = runTest {
        val engine = ClipboardTranslationEngine(now = { testScheduler.currentTime })
        val started = CompletableDeferred<Unit>()
        var cancelled = false
        val job = launch {
            engine.translate("Hello", { true }) {
                started.complete(Unit)
                try { awaitCancellation() } finally { cancelled = true }
            }
        }
        started.await()
        job.cancelAndJoin()
        assertTrue(cancelled)
        assertEquals("你好", engine.translate("Hello", { true }) { "你好" })
    }

    @Test fun queuedRecordRechecksPrivacyBeforeSending() = runTest {
        val engine = ClipboardTranslationEngine(now = { testScheduler.currentTime })
        val gate = CompletableDeferred<Unit>()
        val started = CompletableDeferred<Unit>()
        val first = async { engine.translate("first", { true }) { started.complete(Unit); gate.await(); "第一" } }
        started.await()
        var allowed = true
        var calls = 0
        val second = async { runCatching { engine.translate("second", { allowed }) { calls++; "第二" } } }
        runCurrent()
        allowed = false
        gate.complete(Unit)
        first.await()
        assertTrue(second.await().exceptionOrNull() is CancellationException)
        assertEquals(0, calls)
    }

    @Test fun becomingPrivateCancelsInFlightProviderAndDoesNotCacheIt() = runTest {
        val engine = ClipboardTranslationEngine(now = { testScheduler.currentTime })
        var allowed = true
        var cancelled = false
        val job = async {
            runCatching { engine.translate("private transition", { allowed }) {
                try { awaitCancellation() } finally { cancelled = true }
            } }
        }
        runCurrent()
        allowed = false
        advanceTimeBy(100)
        runCurrent()
        assertTrue(job.await().exceptionOrNull() is CancellationException)
        assertTrue(cancelled)
        allowed = true
        assertEquals("恢复", engine.translate("private transition", { allowed }) { "恢复" })
    }

    @Test fun resultArrivingAfterPrivacyChangeIsDiscardedBeforeNextChunk() = runTest {
        val engine = ClipboardTranslationEngine(now = { testScheduler.currentTime })
        var allowed = true
        var calls = 0
        val source = "a".repeat(3600)
        val result = runCatching {
            engine.translate(source, { allowed }) { calls++; allowed = false; "不可显示" }
        }
        assertTrue(result.exceptionOrNull() is CancellationException)
        assertEquals(1, calls)
        assertEquals("重新翻译\n重新翻译", engine.translate(source, { true }) { "重新翻译" })
    }

    @Test fun privateCallerCannotReadPreviouslyCachedText() = runTest {
        val engine = ClipboardTranslationEngine(now = { testScheduler.currentTime })
        engine.translate("hello", { true }) { "你好" }
        val result = runCatching { engine.translate("hello", { false }) { error("must not send") } }
        assertTrue(result.exceptionOrNull() is CancellationException)
    }

    @Test fun simultaneousDuplicateRequestsReuseOneCompletedTranslation() = runTest {
        val engine = ClipboardTranslationEngine(now = { testScheduler.currentTime })
        var calls = 0
        val first = async { engine.translate("same", { true }) { calls++; delay(10); "相同" } }
        val second = async { engine.translate("same", { true }) { calls++; "重复" } }
        assertEquals("相同", first.await())
        assertEquals("相同", second.await())
        assertEquals(1, calls)
    }

    @Test fun cacheEvictsLeastRecentlyUsedRecordAtCapacity() = runTest {
        val engine = ClipboardTranslationEngine(now = { testScheduler.currentTime }, capacity = 2)
        for (text in listOf("one", "two")) engine.translate(text, { true }) { it }
        engine.translate("one", { true }) { error("cached") }
        engine.translate("three", { true }) { it }
        assertEquals("one", engine.translate("one", { true }) { error("cached") })
        assertEquals("new two", engine.translate("two", { true }) { "new two" })
    }

    @Test fun failedAndOversizedOutputsAreNotCachedAndCannotRetryImmediately() = runTest {
        val engine = ClipboardTranslationEngine(now = { testScheduler.currentTime }, maxOutputCharacters = 4)
        var calls = 0
        assertTrue(runCatching { engine.translate("hello", { true }) { calls++; "12345" } }.isFailure)
        assertTrue(runCatching { engine.translate("hello", { true }) { calls++; "好" } }.isFailure)
        assertEquals(1, calls)
        advanceTimeBy(60_000)
        assertEquals("好", engine.translate("hello", { true }) { "好" })
    }

    @Test fun blankChunkDoesNotTurnPartialTranslationIntoSuccessfulCacheEntry() = runTest {
        val engine = ClipboardTranslationEngine(now = { testScheduler.currentTime })
        val source = "a".repeat(3600)
        var calls = 0
        assertTrue(runCatching { engine.translate(source, { true }) { if (++calls == 1) "片段" else " " } }.isFailure)
        advanceTimeBy(60_000)
        assertEquals("完整\n完整", engine.translate(source, { true }) { "完整" })
    }
}
