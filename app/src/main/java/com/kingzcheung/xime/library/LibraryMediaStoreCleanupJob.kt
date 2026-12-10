package com.kingzcheung.xime.library

import android.app.job.JobParameters
import android.app.job.JobService
import android.util.Log
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.Job
import kotlinx.coroutines.cancel
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

/** Cleans only exact, owned MediaStore entries recorded by an explicit attachment handoff. */
class LibraryMediaStoreCleanupJob : JobService() {
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
    private var current: Job? = null
    override fun onStartJob(params: JobParameters): Boolean {
        current = scope.launch {
            val failed = runCatching { LibraryMediaStoreDelivery.cleanup(applicationContext) }.exceptionOrNull()
            if (failed != null) Log.w("LibraryDelivery", "media_cleanup_failed kind=${failed.javaClass.simpleName}")
            withContext(Dispatchers.Main) { jobFinished(params, failed != null) }
        }
        return true
    }
    override fun onStopJob(params: JobParameters): Boolean { current?.cancel(); current = null; return true }
    override fun onDestroy() { scope.cancel(); super.onDestroy() }
}
