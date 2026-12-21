package com.kingzcheung.xime.remote

import android.graphics.RectF
import android.graphics.SurfaceTexture
import android.view.Gravity
import android.view.Surface
import android.view.TextureView
import android.widget.FrameLayout
import java.nio.ByteBuffer
import kotlin.math.roundToInt

internal class AssistPlayer(
    private val parent: FrameLayout, private val bottom: Int,
    val revision: Long, val width: Int, val height: Int,
    private val config: ByteArray, private val ready: () -> Unit, private val fail: () -> Unit
) : TextureView.SurfaceTextureListener {
    private val texture = TextureView(parent.context)
    private var surface: Surface? = null
    private val decoder = AssistDecoder { error() }
    private val waiting = ArrayDeque<ByteBuffer>()
    private var closed = false
    private var rendered = false
    private val watchdog = Runnable { if (!rendered) error() }
    val bounds get() = RectF(texture.left.toFloat(), texture.top.toFloat(), texture.right.toFloat(), texture.bottom.toFloat())
    fun bitmap() = texture.bitmap
    fun open() {
        val scale = minOf(parent.width.toFloat() / width, (parent.height - bottom).toFloat() / height)
        check(scale > 0)
        texture.surfaceTextureListener = this
        parent.addView(texture, 0, FrameLayout.LayoutParams((width * scale).roundToInt(),
            (height * scale).roundToInt(), Gravity.CENTER).apply { bottomMargin = bottom / 2 })
        parent.postDelayed(watchdog, 2400)
    }
    fun push(bytes: ByteBuffer) {
        if (closed) return
        if (surface == null) {
            check(waiting.size < 12)
            waiting.addLast(bytes)
        } else decoder.push(bytes)
    }
    override fun onSurfaceTextureAvailable(st: SurfaceTexture, w: Int, h: Int) {
        runCatching {
            st.setDefaultBufferSize(width, height)
            val output = Surface(st)
            surface = output
            decoder.start(output, width, height, config)
            while (waiting.isNotEmpty()) decoder.push(waiting.removeFirst())
        }.onFailure { error() }
    }
    override fun onSurfaceTextureSizeChanged(st: SurfaceTexture, w: Int, h: Int) = Unit
    override fun onSurfaceTextureDestroyed(st: SurfaceTexture): Boolean { error(); return true }
    override fun onSurfaceTextureUpdated(st: SurfaceTexture) {
        if (!closed) {
            rendered = true
            ready()
        }
    }
    private fun error() { parent.post { if (!closed) fail() } }
    fun close() {
        closed = true
        parent.removeCallbacks(watchdog)
        texture.surfaceTextureListener = null
        decoder.close()
        surface?.release()
        parent.removeView(texture)
    }
}
