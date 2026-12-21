package com.kingzcheung.xime.learning

import android.app.job.JobInfo
import android.app.job.JobParameters
import android.app.job.JobScheduler
import android.app.job.JobService
import android.content.ComponentName
import android.content.Context
import kotlinx.coroutines.*

/** Persistent network-constrained fallback for process death and background limits. */
class HabitSyncJob : JobService() {
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
    private val running = mutableMapOf<Int, Job>()

    override fun onStartJob(params: JobParameters): Boolean {
        val task = scope.launch(start = CoroutineStart.LAZY) {
            val retry = withContext(Dispatchers.IO) {
                HabitCloud.background(applicationContext, params.jobId == PERIODIC)
            }
            if (running.remove(params.jobId) === coroutineContext[Job]) jobFinished(params, retry)
        }
        running.put(params.jobId, task)?.cancel()
        task.start()
        return true
    }

    override fun onStopJob(params: JobParameters): Boolean {
        running.remove(params.jobId)?.cancel()
        return params.jobId == PENDING
    }

    override fun onDestroy() {
        scope.cancel()
        super.onDestroy()
    }

    companion object {
        private const val PERIODIC = 0x48425401
        private const val PENDING = 0x48425402

        internal fun schedule(c: Context, afterMillis: Long? = null) {
            runCatching {
                val scheduler = c.getSystemService(JobScheduler::class.java) ?: return
                val id = if (afterMillis == null) PERIODIC else PENDING
                if (scheduler.getPendingJob(id) != null) return
                val job = JobInfo.Builder(id, ComponentName(c, HabitSyncJob::class.java))
                    .setRequiredNetworkType(JobInfo.NETWORK_TYPE_ANY)
                    .setBackoffCriteria(30_000L, JobInfo.BACKOFF_POLICY_EXPONENTIAL)
                    .setPersisted(true)
                if (afterMillis == null) job.setPeriodic(15 * 60_000L)
                else job.setMinimumLatency(afterMillis)
                scheduler.schedule(job.build())
            }
        }

        internal fun stop(c: Context) {
            runCatching {
                val scheduler = c.getSystemService(JobScheduler::class.java) ?: return
                scheduler.cancel(PENDING)
                scheduler.cancel(PERIODIC)
            }
        }
    }
}
