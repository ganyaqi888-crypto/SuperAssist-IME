package com.kingzcheung.xime.settings

import android.app.job.JobParameters
import android.app.job.JobService
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.launch
import java.util.concurrent.ConcurrentHashMap

/** Android keeps pending work across process death/reboot and waits for a network. */
class PersonalSettingsBackupJob : JobService() {
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
    private val jobs = ConcurrentHashMap<Int, Job>()
    override fun onStartJob(params: JobParameters): Boolean {
        jobs[params.jobId] = scope.launch {
            val retry = AutomaticSettingsBackup.perform(applicationContext)
            jobs.remove(params.jobId)
            jobFinished(params, retry)
            AutomaticSettingsBackup.finished(applicationContext, retry)
        }
        return true
    }
    override fun onStopJob(params: JobParameters): Boolean {
        jobs.remove(params.jobId)?.cancel()
        return AutomaticSettingsBackup.status.value.enabled
    }
    override fun onDestroy() { scope.cancel(); super.onDestroy() }
}
