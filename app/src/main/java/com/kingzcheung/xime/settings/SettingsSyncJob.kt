package com.kingzcheung.xime.settings

import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.app.job.JobInfo
import android.app.job.JobParameters
import android.app.job.JobScheduler
import android.app.job.JobService
import android.content.ComponentName
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import com.kingzcheung.xime.platform.AndroidPlatform
import com.kingzcheung.xime.MainActivity
import kotlinx.coroutines.*
import java.util.concurrent.ConcurrentHashMap

class SettingsSyncJob : JobService() {
    private val jobs = ConcurrentHashMap<Int,Job>()
    private val scope = CoroutineScope(SupervisorJob()+Dispatchers.IO)
    override fun onStartJob(params: JobParameters): Boolean {
        jobs[params.jobId] = scope.launch {
            val retry = SettingsSync.sync(applicationContext)
            jobs.remove(params.jobId)
            if (isActive) jobFinished(params,retry)
        }
        return true
    }
    override fun onStopJob(params: JobParameters): Boolean {
        jobs.remove(params.jobId)?.cancel()
        return SettingsSync.state.value.role != SettingsSync.Role.OFF
    }
    override fun onDestroy() { scope.cancel(); super.onDestroy() }
    companion object {
        private const val POLL = 0x43594301
        private const val EDIT = 0x43594302
        private const val CHANNEL = "settings-review-v1"
        internal fun schedule(c: Context, change: Boolean = false) {
            runCatching {
                val scheduler = c.getSystemService(JobScheduler::class.java)
                val id = if (change) EDIT else POLL
                if (scheduler.getPendingJob(id) != null) return
                val job = JobInfo.Builder(id, ComponentName(c, SettingsSyncJob::class.java))
                    .setRequiredNetworkType(JobInfo.NETWORK_TYPE_ANY).setPersisted(true)
                    .setBackoffCriteria(30000L, JobInfo.BACKOFF_POLICY_EXPONENTIAL)
                if (change) job.setMinimumLatency(12000L) else job.setPeriodic(15*60*1000L)
                scheduler.schedule(job.build())
            }
        }
        internal fun stop(c: Context) {
            val js = c.getSystemService(JobScheduler::class.java)
            js.cancel(POLL); js.cancel(EDIT)
            notify(c,emptyList())
        }
        internal fun notify(c: Context, reviews: List<SettingsSync.Review>) {
            runCatching {
                val nm = c.getSystemService(NotificationManager::class.java)
                if (reviews.isEmpty()) { nm.cancel(POLL); return }
                nm.createNotificationChannel(NotificationChannel(CHANNEL,"设置提议",NotificationManager.IMPORTANCE_DEFAULT)
                    .apply { setShowBadge(true) })
                if (AndroidPlatform.postNotifications && c.checkSelfPermission("android.permission.POST_NOTIFICATIONS") != PackageManager.PERMISSION_GRANTED) return
                val open = Intent(c,MainActivity::class.java).putExtra("open_fragment","settings_sync")
                    .addFlags(Intent.FLAG_ACTIVITY_CLEAR_TOP or Intent.FLAG_ACTIVITY_SINGLE_TOP)
                val intent = PendingIntent.getActivity(c,POLL,open,PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT)
                val notice = Notification.Builder(c,CHANNEL)
                    .setSmallIcon(android.R.drawable.ic_popup_sync).setContentTitle("有新的输入法设置提议")
                    .setContentText("来自 " + reviews.size + " 台设备，点此审核")
                    .setVisibility(Notification.VISIBILITY_PRIVATE).setNumber(reviews.size)
                    .setOnlyAlertOnce(true).setContentIntent(intent).setAutoCancel(false).build()
                nm.notify(POLL,notice)
            }
        }
    }
}
