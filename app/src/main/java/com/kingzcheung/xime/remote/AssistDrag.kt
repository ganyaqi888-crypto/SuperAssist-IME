package com.kingzcheung.xime.remote

import android.accessibilityservice.AccessibilityService.GestureResultCallback
import android.accessibilityservice.GestureDescription
import android.accessibilityservice.GestureDescription.StrokeDescription
import android.graphics.Path
import android.os.Handler
import android.os.Looper
import java.nio.ByteBuffer

// Main thread. Keep at most one pending endpoint, preserving the final finger-up.
internal class AssistDrag {
    private val handler = Handler(Looper.getMainLooper())
    private var stroke: StrokeDescription? = null
    private var busy = false
    private var generation = 0
    private var x = 0f
    private var y = 0f
    private var nextX = 0f
    private var nextY = 0f
    private var pending = false
    private var last = false
    private var pump: (() -> Unit)? = null
    private val timeout = Runnable {
        if (last || busy) cancel() else {
            last = true
            pending = true
            pump?.invoke()
        }
    }

    fun cancel() {
        handler.removeCallbacks(timeout)
        generation++
        pump = null
        stroke = null
        busy = false
        pending = false
        last = false
    }

    fun move(service: AssistControl, bytes: ByteArray, width: Int, height: Int, valid: () -> Boolean): Boolean {
        if (bytes.size != 17) return false
        val packet = ByteBuffer.wrap(bytes)
        val kind = packet.get().toInt()
        val points = FloatArray(4) { packet.float }
        if (points.any { it !in 0f..1f } || kind !in 0..2) return false
        if (kind == 0) {
            cancel()
            x = points[0] * (width - 1)
            y = points[1] * (height - 1)
            val token = generation
            pump = run@{
                if (token != generation || busy || !pending) return@run
                if (!valid()) { cancel(); return@run }
                val path = Path().apply { moveTo(x, y); lineTo(nextX, nextY) }
                x = nextX
                y = nextY
                val end = last
                pending = false
                busy = true
                val sent = runCatching {
                    val segment = stroke?.continueStroke(path, 0, 16, !end)
                        ?: StrokeDescription(path, 0, 16, !end)
                    stroke = segment
                    service.dispatchGesture(GestureDescription.Builder().addStroke(segment).build(),
                        object : GestureResultCallback() {
                            override fun onCompleted(gestureDescription: GestureDescription) {
                                if (token != generation) return
                                busy = false
                                if (end) cancel() else pump?.invoke()
                            }
                            override fun onCancelled(gestureDescription: GestureDescription) {
                                if (token == generation) cancel()
                            }
                        }, handler)
                }.getOrDefault(false)
                if (!sent) cancel()
            }
        }
        if (pump == null || last) return false
        nextX = points[2] * (width - 1)
        nextY = points[3] * (height - 1)
        last = kind == 2
        pending = true
        handler.removeCallbacks(timeout)
        handler.postDelayed(timeout, 600)
        pump?.invoke()
        return true
    }
}
