package com.kingzcheung.xime.settings

import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Job
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch

/** Only the quiet-period timer is replaceable; an upload already started remains independent. */
internal class SettingsBackupDebouncer(
    private val scope: CoroutineScope,
    private val quietMs: Long,
    private val waitForQuiet: suspend (Long) -> Unit = { delay(it) },
    private val action: suspend () -> Unit,
) {
    private var waiting: Job? = null
    private var generation = 0L

    @Synchronized fun signal() {
        val current = ++generation
        waiting?.cancel()
        waiting = scope.launch {
            waitForQuiet(quietMs)
            synchronized(this@SettingsBackupDebouncer) {
                if (current != generation) return@launch
                waiting = null
                // Launch in the application scope, not as a child of the replaceable timer.
                scope.launch { action() }
            }
        }
    }

    @Synchronized fun cancelWaiting() {
        generation++
        waiting?.cancel()
        waiting = null
    }
}
