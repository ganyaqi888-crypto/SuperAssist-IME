package com.kingzcheung.xime.remote

import android.app.KeyguardManager
import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.app.Service
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.content.IntentFilter
import android.content.pm.ServiceInfo
import android.content.res.Configuration
import android.graphics.Bitmap
import android.graphics.PixelFormat
import android.hardware.display.DisplayManager
import android.hardware.display.VirtualDisplay
import android.media.ImageReader
import android.media.projection.MediaProjection
import android.media.projection.MediaProjectionManager
import com.kingzcheung.xime.platform.AndroidPlatform
import android.os.Handler
import android.os.HandlerThread
import android.os.IBinder
import android.os.Looper
import android.os.SystemClock
import android.util.DisplayMetrics
import android.view.WindowManager
import androidx.core.app.ServiceCompat
import androidx.core.content.ContextCompat
import androidx.core.content.IntentCompat
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import java.io.ByteArrayOutputStream
import java.nio.ByteBuffer
import kotlin.math.roundToInt

class AssistHostService : Service() {
    private val main = Handler(Looper.getMainLooper())
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
    private var projection: MediaProjection? = null
    private var display: VirtualDisplay? = null
    private var reader: ImageReader? = null
    @Volatile private var encoder: AssistEncoder? = null
    private var useVideo = false
    private var quality = 0
    private var density = 0
    private val drag = AssistDrag()

    private fun detach() {
        drag.cancel()
        display?.surface = null
        val old = encoder ?: return
        encoder = null
        capture?.looper?.let { Handler(it).post { old.close() } }
    }

    private fun fallback() {
        if (closing || !useVideo) return
        useVideo = false
        detach()
        val current = snapshot ?: return
        val next = Snapshot(current.target, ++revision)
        snapshot = next
        attach(next)
    }

    private fun attach(next: Snapshot) {
        val peer = link ?: return
        val images = reader ?: return
        if (!useVideo) {
            display?.resize(images.width, images.height, density)
            display?.surface = images.surface
            return
        }
        val edge = when (quality) { 1 -> 1280; 3 -> 2400; else -> 1920 }
        val scale = minOf(1.0, edge.toDouble() / maxOf(width, height))
        fun size(value: Int) = ((value * scale / 8).roundToInt() * 8).coerceAtLeast(8)
        val handler = Handler(capture!!.looper)
        lateinit var video: AssistEncoder
        video = AssistEncoder(handler, peer, next.revision, size(width), size(height), quality,
            { !closing && snapshot === next && encoder === video },
            { deliveredRevision = next.revision },
            { main.post { if (encoder === video) fallback() } })
        encoder = video
        handler.post {
            if (encoder !== video) return@post
            val surface = runCatching { video.start() }.getOrNull()
            main.post ready@{
                if (closing || encoder !== video || snapshot !== next) return@ready
                if (surface == null) { fallback(); return@ready }
                runCatching {
                    display?.resize(video.width, video.height, density)
                    display?.surface = surface
                }.onFailure { fallback() }
            }
        }
        main.postDelayed({
            if (encoder === video && deliveredRevision != next.revision) fallback()
        }, 2400)
    }
    private var capture: HandlerThread? = null
    private var link: AssistLink? = null
    private var monitorRegistered = false
    private var width = 0
    private var height = 0
    private data class Target(val window: AssistControl.Window, val editor: Long?)
    private data class Snapshot(val target: Target, val revision: Long)
    @Volatile private var snapshot: Snapshot? = null
    private var revision = 0L
    @Volatile private var closing = false

    private val screenOff = object : BroadcastReceiver() {
        override fun onReceive(context: Context, intent: Intent) = stopSession()
    }

    private val checkForeground = object : Runnable {
        override fun run() {
            if (closing) return
            if (locked() || AssistControl.current == null) {
                stopSession()
                return
            }
            val target = runCatching { currentTarget() }.getOrNull()
            val prior = snapshot
            if (target == null && prior != null) {
                snapshot = null
                detach()
                capture?.looper?.let { looper ->
                    Handler(looper).post {
                        if (snapshot == null && !closing) runCatching { link?.send(AssistLink.PAUSED) }
                    }
                }
            } else if (target != null && target != prior?.target) {
                val next = Snapshot(target, ++revision)
                snapshot = next
                detach()
                attach(next)
                main.postDelayed({
                    if (!closing && !useVideo && snapshot === next && deliveredRevision != next.revision) {
                        display?.surface = null
                        display?.surface = reader?.surface
                    }
                }, 800)
            }
            main.postDelayed(this, 80)
        }
    }

    override fun onBind(intent: Intent?): IBinder? = null

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        if (intent?.action == STOP) {
            stopSession()
            return START_NOT_STICKY
        }
        if (link != null) return START_NOT_STICKY
        val accepted = pending?.takeIf { it.id == intent?.getLongExtra(ID, -1L) }
        if (accepted == null) {
            stopSelf()
            return START_NOT_STICKY
        }
        pending = null
        link = accepted.link
        active = this
        try {
            ServiceCompat.startForeground(this, NOTIFICATION_ID, notification(),
                ServiceInfo.FOREGROUND_SERVICE_TYPE_MEDIA_PROJECTION)
            check(!locked() && AssistControl.current != null)
            val grant = requireNotNull(IntentCompat.getParcelableExtra(intent!!, GRANT, Intent::class.java))
            val manager = getSystemService(MediaProjectionManager::class.java)
            val session = requireNotNull(manager.getMediaProjection(android.app.Activity.RESULT_OK, grant))
            projection = session
            startCapture(session, accepted.link)
            ContextCompat.registerReceiver(this, screenOff, IntentFilter(Intent.ACTION_SCREEN_OFF),
                ContextCompat.RECEIVER_NOT_EXPORTED)
            monitorRegistered = true
            main.post(checkForeground)
            main.postDelayed(::stopSession, 15 * 60_000L)
            scope.launch { receive(accepted.link) }
        } catch (_: Exception) {
            stopSession()
        }
        return START_NOT_STICKY
    }

    private fun startCapture(session: MediaProjection, peer: AssistLink) {
        val wm = getSystemService(WindowManager::class.java)
        @Suppress("DEPRECATION")
        val metrics = DisplayMetrics().also { wm.defaultDisplay.getRealMetrics(it) }
        width = metrics.widthPixels
        height = metrics.heightPixels
        density = metrics.densityDpi
        useVideo = peer.streaming && AndroidPlatform.videoSession
        val hd = peer.localHD
        val edge = if (hd) AssistLink.HD_EDGE else 960
        val scale = minOf(1.0, edge.toDouble() / maxOf(width, height))
        val imageWidth = (width * scale).roundToInt().coerceAtLeast(1)
        val imageHeight = (height * scale).roundToInt().coerceAtLeast(1)
        val thread = HandlerThread("AssistCapture").apply { start() }
        capture = thread
        val handler = Handler(thread.looper)
        val images = ImageReader.newInstance(imageWidth, imageHeight, PixelFormat.RGBA_8888, 2)
        reader = images
        session.registerCallback(object : MediaProjection.Callback() {
            override fun onStop() = stopSession()
            override fun onCapturedContentResize(w: Int, h: Int) {
                if (w != width || h != height) stopSession()
            }
            override fun onCapturedContentVisibilityChanged(isVisible: Boolean) {
                if (!isVisible) stopSession()
            }
        }, main)
        display = requireNotNull(session.createVirtualDisplay(
            "SuperAssist", imageWidth, imageHeight, metrics.densityDpi,
            DisplayManager.VIRTUAL_DISPLAY_FLAG_AUTO_MIRROR, null, null, null,
        ))
        handler.post {
            try {
                peer.send(AssistLink.START)
                if (snapshot == null) peer.send(AssistLink.PAUSED)
            } catch (_: Exception) {
                main.post(::stopSession)
            }
        }
        // Coalesce bursts before acquisition so a static screen's final frame is still sent.
        var nextFrameAt = 0L
        var scheduled = false
        val frame by lazy { Bitmap.createBitmap(imageWidth, imageHeight, Bitmap.Config.ARGB_8888) }
        val packed by lazy { ByteBuffer.allocateDirect(imageWidth * imageHeight * 4) }
        val encoded = ByteArrayOutputStream(128 * 1024)
        val qualities = if (hd) intArrayOf(80, 60, 35) else intArrayOf(65, 40)
        fun transmit(target: Snapshot?) {
            scheduled = false
            if (closing) return
            try {
                images.acquireLatestImage()?.use { image ->
                    val frameTarget = target ?: return@use
                    if (closing || snapshot !== frameTarget) return@use
                    nextFrameAt = SystemClock.uptimeMillis() + if (hd) 42L else 85L
                    val plane = image.planes.first()
                    val source = plane.buffer
                    val row = imageWidth * 4
                    if (plane.pixelStride != 4) return@use
                    if (plane.rowStride == row) {
                        frame.copyPixelsFromBuffer(source)
                    } else {
                        packed.clear()
                        val offset = source.position()
                        for (y in 0 until imageHeight) {
                            val start = offset + y * plane.rowStride
                            source.limit(start + row)
                            source.position(start)
                            packed.put(source)
                        }
                        packed.flip()
                        frame.copyPixelsFromBuffer(packed)
                    }
                    for (quality in qualities) {
                        if (closing || snapshot !== frameTarget) return@use
                        encoded.reset()
                        encoded.write(ByteBuffer.allocate(8).putLong(frameTarget.revision).array())
                        if (!frame.compress(Bitmap.CompressFormat.JPEG, quality, encoded) ||
                            encoded.size() >= AssistLink.MAX_PAYLOAD) continue
                        if (closing || snapshot !== frameTarget) return@use
                        peer.send(AssistLink.FRAME, encoded.toByteArray())
                        deliveredRevision = frameTarget.revision
                        break
                    }
                }
            } catch (_: Exception) {
                main.post(::stopSession)
            }
        }
        images.setOnImageAvailableListener({
            if (!scheduled && !closing) {
                scheduled = true
                val target = snapshot
                handler.postAtTime({ transmit(target) }, maxOf(SystemClock.uptimeMillis(), nextFrameAt))
            }
        }, handler)
    }

    @Volatile private var deliveredRevision = 0L

    private suspend fun receive(peer: AssistLink) {
        try {
            while (scope.isActive && !closing) {
                val message = peer.read()
                when (message.type) {
                    AssistLink.PING -> peer.send(AssistLink.PING, if (message.data.size == 8) message.data else byteArrayOf())
                    AssistLink.ACK -> if (message.data.size == 16) {
                        val ack = ByteBuffer.wrap(message.data)
                        if (ack.long == snapshot?.revision) encoder?.acknowledged = ack.long.coerceIn(0L, SystemClock.elapsedRealtime())
                    }
                    AssistLink.JPEG_ONLY -> withContext(Dispatchers.Main.immediate) { fallback() }
                    AssistLink.QUALITY -> withContext(Dispatchers.Main.immediate) {
                        val mode = message.data.singleOrNull()?.toInt()
                        val prior = snapshot
                        if (!closing && useVideo && prior != null && mode != null && mode in 0..3 && mode != quality) {
                            quality = mode
                            val next = Snapshot(prior.target, ++revision)
                            snapshot = next
                            detach()
                            attach(next)
                        }
                    }
                    AssistLink.STOP -> return
                    AssistLink.TOUCH, AssistLink.TEXT, AssistLink.BACK, AssistLink.HOME, AssistLink.RECENTS, AssistLink.DRAG -> {
                        val inserted = withContext(Dispatchers.Main.immediate) { runCommand(message) }
                        if (message.type == AssistLink.TEXT) {
                            peer.send(AssistLink.TEXT_RESULT, byteArrayOf(if (inserted) 1 else 0))
                        }
                    }
                    else -> return
                }
            }
        } catch (_: Exception) {
            // Losing the connection revokes the session.
        } finally {
            main.post(::stopSession)
        }
    }

    private fun runCommand(message: AssistLink.Message): Boolean {
        if (message.data.size < 8 || closing || locked()) return false
        val sentRevision = ByteBuffer.wrap(message.data).long
        val observed = snapshot ?: return false
        if (observed.revision != sentRevision || currentTarget() != observed.target) return false
        val controller = AssistControl.current ?: return false
        val data = message.data.copyOfRange(8, message.data.size)
        if (message.type == AssistLink.DRAG && link?.streaming == true) {
            return drag.move(controller, data, width, height) {
                !closing && snapshot === observed && !locked() && currentTarget() == observed.target
            }
        }
        drag.cancel()
        return when (message.type) {
            AssistLink.TOUCH -> controller.touch(data, width, height)
            AssistLink.BACK -> data.isEmpty() &&
                controller.performGlobalAction(android.accessibilityservice.AccessibilityService.GLOBAL_ACTION_BACK)
            AssistLink.HOME -> data.isEmpty() && link?.enhanced == true &&
                controller.performGlobalAction(android.accessibilityservice.AccessibilityService.GLOBAL_ACTION_HOME)
            AssistLink.RECENTS -> data.isEmpty() && link?.enhanced == true &&
                controller.performGlobalAction(android.accessibilityservice.AccessibilityService.GLOBAL_ACTION_RECENTS)
            AssistLink.TEXT -> data.size in 1..AssistLink.MAX_TEXT_BYTES &&
                observed.target.editor?.let { editor ->
                    AssistEditor.commit?.invoke(observed.target.window.packageName, editor, data.decodeToString())
                } == true
            else -> false
        }
    }

    private fun currentTarget(): Target? = AssistControl.current?.foregroundWindow()?.let { window ->
        Target(window, AssistEditor.editor?.invoke(window.packageName))
    }

    private fun locked(): Boolean = getSystemService(KeyguardManager::class.java).isKeyguardLocked

    override fun onConfigurationChanged(newConfig: Configuration) {
        super.onConfigurationChanged(newConfig)
        stopSession()
    }

    private fun notification(): Notification {
        getSystemService(NotificationManager::class.java).createNotificationChannel(
            NotificationChannel(CHANNEL, getString(com.kingzcheung.xime.R.string.remote_assist_title), NotificationManager.IMPORTANCE_HIGH),
        )
        val stop = PendingIntent.getService(this, 0, Intent(this, AssistHostService::class.java).setAction(STOP),
            PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT)
        return Notification.Builder(this, CHANNEL)
            .setSmallIcon(android.R.drawable.ic_menu_view)
            .setContentTitle(getString(com.kingzcheung.xime.R.string.remote_assist_title))
            .setContentText("正在共享屏幕与触控，点此停止")
            .setContentIntent(stop)
            .setOngoing(true)
            .build()
    }

    private fun stopSession() {
        if (closing) return
        closing = true
        snapshot = null
        runCatching { link?.close() }
        stopSelf()
    }

    override fun onDestroy() {
        closing = true
        snapshot = null
        if (active === this) active = null
        main.removeCallbacksAndMessages(null)
        if (monitorRegistered) unregisterReceiver(screenOff)
        runCatching { link?.close() }
        scope.cancel()
        detach()
        display?.release()
        reader?.close()
        capture?.quitSafely()
        projection?.stop()
        super.onDestroy()
    }

    companion object {
        private const val GRANT = "projection"
        private const val ID = "acceptance"
        private const val STOP = "stop"
        internal const val CHANNEL = "remote_assist"
        private const val NOTIFICATION_ID = 51801
        private data class Accepted(val id: Long, val link: AssistLink)
        private var pending: Accepted? = null
        private var active: AssistHostService? = null

        internal fun isActive(): Boolean = active != null || pending != null

        internal fun start(context: Context, permission: Intent, connection: AssistLink) {
            check(!isActive())
            val id = SystemClock.elapsedRealtimeNanos()
            pending = Accepted(id, connection)
            try {
                ContextCompat.startForegroundService(context, Intent(context, AssistHostService::class.java)
                    .putExtra(GRANT, permission).putExtra(ID, id))
            } catch (failure: Exception) {
                pending = null
                connection.close()
                throw failure
            }
            Handler(Looper.getMainLooper()).postDelayed({
                pending?.takeIf { it.id == id }?.let { expired ->
                    pending = null
                    runCatching { expired.link.close() }
                }
            }, AssistLink.TIMEOUT_MS.toLong())
        }

        internal fun stopActive() {
            active?.stopSession()
            pending?.let { runCatching { it.link.close() } }
            pending = null
        }
    }
}
