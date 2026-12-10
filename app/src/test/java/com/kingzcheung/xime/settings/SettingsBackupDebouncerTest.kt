package com.kingzcheung.xime.settings

import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.withTimeout
import org.junit.Assert.*
import org.junit.Test

class SettingsBackupDebouncerTest {
    @Test fun `successive changes coalesce before upload and do not cancel an active upload`() = runBlocking {
        withTimeout(3000) {
            val scope = CoroutineScope(coroutineContext + SupervisorJob())
            val waiting = Channel<Unit>(Channel.UNLIMITED)
            val releaseTimer = Channel<Unit>()
            val started = Channel<Int>(Channel.UNLIMITED)
            val releaseUpload = CompletableDeferred<Unit>()
            val finished = CompletableDeferred<Unit>()
            var calls = 0
            val debounce = SettingsBackupDebouncer(scope, 15_000, waitForQuiet = {
                waiting.send(Unit); releaseTimer.receive()
            }) {
                started.send(++calls)
                releaseUpload.await()
                finished.complete(Unit)
            }
            try {
                debounce.signal(); waiting.receive()
                debounce.signal(); waiting.receive()
                debounce.signal(); waiting.receive()
                assertEquals(0, calls)
                releaseTimer.send(Unit)
                assertEquals(1, started.receive())
                // Another change cancels only its timer; it must not cancel upload #1.
                debounce.signal(); waiting.receive()
                debounce.cancelWaiting()
                releaseUpload.complete(Unit)
                finished.await()
                assertEquals(1, calls)
            } finally { scope.cancel() }
        }
    }

    @Test fun `disabling before quiet period cancels the pending upload`() = runBlocking {
        withTimeout(3000) {
            val scope = CoroutineScope(coroutineContext + SupervisorJob())
            val waiting = CompletableDeferred<Unit>()
            val timer = CompletableDeferred<Unit>()
            var calls = 0
            val debounce = SettingsBackupDebouncer(scope, 15_000, waitForQuiet = {
                waiting.complete(Unit); timer.await()
            }) { calls++ }
            try {
                debounce.signal(); waiting.await()
                debounce.cancelWaiting(); timer.complete(Unit)
                kotlinx.coroutines.yield()
                assertEquals(0, calls)
            } finally { scope.cancel() }
        }
    }
}
