package com.kingzcheung.xime.remote

import android.media.MediaCodec
import android.media.MediaCodecInfo
import android.media.MediaCodecList
import android.media.MediaFormat
import com.kingzcheung.xime.platform.AndroidPlatform
import android.os.Bundle
import android.os.Handler
import android.os.SystemClock
import android.view.Surface
import java.nio.ByteBuffer

private fun hardware(encode: Boolean): MediaCodec {
    check(AndroidPlatform.videoSession)
    val info = MediaCodecList(MediaCodecList.REGULAR_CODECS).codecInfos.first {
        it.isEncoder == encode && it.isHardwareAccelerated &&
            it.supportedTypes.any { type -> type.equals("video/avc", true) }
    }
    return MediaCodec.createByCodecName(info.name)
}

// One encoder instance per authorized window revision. Never carry prediction frames across pauses.
internal class AssistEncoder(
    private val handler: Handler, private val peer: AssistLink,
    private val revision: Long, val width: Int, val height: Int,
    private val mode: Int, private val valid: () -> Boolean,
    private val sent: () -> Unit, private val failed: () -> Unit
) : MediaCodec.Callback() {
    private var codec: MediaCodec? = null
    private var input: Surface? = null
    private var config = byteArrayOf()
    private var first = true
    private val ceiling = when (mode) { 1 -> 4500000; 2 -> 10000000; 3 -> 16000000; else -> if (peer.localHD) 10000000 else 5000000 }
    private var bitrate = ceiling
    @Volatile var acknowledged = 0L
    private var adjusted = 0L
    private var skipUntilKey = false

    fun start(): Surface {
        val c = hardware(true)
        codec = c
        val format = MediaFormat.createVideoFormat("video/avc", width, height).apply {
            setInteger(MediaFormat.KEY_COLOR_FORMAT, MediaCodecInfo.CodecCapabilities.COLOR_FormatSurface)
            setInteger(MediaFormat.KEY_BIT_RATE, bitrate)
            setInteger(MediaFormat.KEY_FRAME_RATE, 60)
            setInteger(MediaFormat.KEY_I_FRAME_INTERVAL, 1)
            setInteger(MediaFormat.KEY_PRIORITY, 0)
            setLong(MediaFormat.KEY_REPEAT_PREVIOUS_FRAME_AFTER, 250000L)
            setInteger("max-bframes", 0)
            setFloat("max-fps-to-encoder", 60f)
        }
        c.setCallback(this, handler)
        c.configure(format, null, null, MediaCodec.CONFIGURE_FLAG_ENCODE)
        val surface = c.createInputSurface()
        input = surface
        c.start()
        return surface
    }

    override fun onInputBufferAvailable(c: MediaCodec, index: Int) = Unit
    override fun onError(c: MediaCodec, error: MediaCodec.CodecException) { if (valid()) failed() }
    override fun onOutputFormatChanged(c: MediaCodec, format: MediaFormat) {
        fun data(i: Int): ByteArray {
            val buf = format.getByteBuffer("csd-$i")?.duplicate() ?: return byteArrayOf()
            return ByteArray(buf.remaining()).also { buf.get(it) }
        }
        config = data(0) + data(1)
    }

    override fun onOutputBufferAvailable(c: MediaCodec, index: Int, info: MediaCodec.BufferInfo) {
        if (codec !== c) return
        try {
            if (!valid() || info.size == 0) return
            val buf = requireNotNull(c.getOutputBuffer(index))
            if (info.flags and MediaCodec.BUFFER_FLAG_CODEC_CONFIG != 0) {
                if (config.isEmpty()) config = ByteArray(info.size).also { buf.get(it) }
                return
            }
            val key = info.flags and MediaCodec.BUFFER_FLAG_KEY_FRAME != 0
            if ((first || skipUntilKey) && !key) return
            val now = SystemClock.elapsedRealtime()
            val feedback = acknowledged
            if (mode == 0 && feedback > 0 && now - adjusted >= 500) {
                val lag = now - feedback
                val next = when {
                    lag > 160 -> (bitrate * 7 / 10).coerceAtLeast(1200000)
                    lag < 85 -> (bitrate + 500000).coerceAtMost(ceiling)
                    else -> bitrate
                }
                if (next != bitrate) {
                    c.setParameters(Bundle().apply { putInt(MediaCodec.PARAMETER_KEY_VIDEO_BITRATE, next) })
                    bitrate = next
                }
                adjusted = now
            }
            // Dropping a reference frame requires a new IDR before resuming.
            if (!key && feedback > 0 && now - feedback > 350 && !skipUntilKey) {
                skipUntilKey = true
                c.setParameters(Bundle().apply { putInt(MediaCodec.PARAMETER_KEY_REQUEST_SYNC_FRAME, 0) })
                return
            }
            skipUntilKey = false
            val header = if (first) config else byteArrayOf()
            check(!first || header.isNotEmpty())
            check(info.size + header.size + 28 < AssistLink.MAX_PAYLOAD)
            val packet = ByteBuffer.allocate(28 + header.size + info.size)
                .putLong(revision).putLong(now).putInt(width).putInt(height).putInt(header.size)
                .put(header).put(buf).array()
            if (!valid()) return
            peer.send(AssistLink.VIDEO, packet)
            first = false
            sent()
        } catch (_: Exception) {
            if (valid()) failed()
        } finally {
            runCatching { c.releaseOutputBuffer(index, false) }
        }
    }

    fun close() {
        val c = codec
        codec = null
        runCatching { c?.release() }
        input?.release()
        input = null
    }
}

internal class AssistDecoder(private val failed: () -> Unit) : MediaCodec.Callback() {
    private var codec: MediaCodec? = null
    private val available = ArrayDeque<Int>()
    private val frames = ArrayDeque<ByteBuffer>()
    private var pts = 0L

    fun start(surface: Surface, width: Int, height: Int, csd: ByteArray) {
        val c = hardware(false)
        codec = c
        val format = MediaFormat.createVideoFormat("video/avc", width, height).apply {
            val split = (4 until csd.size - 4).firstOrNull { i ->
                csd[i].toInt() == 0 && csd[i+1].toInt() == 0 && csd[i+2].toInt() == 0 &&
                    csd[i+3].toInt() == 1 && (csd[i+4].toInt() and 31) == 8
            }
            if (split != null) {
                setByteBuffer("csd-0", ByteBuffer.wrap(csd.copyOfRange(0, split)))
                setByteBuffer("csd-1", ByteBuffer.wrap(csd.copyOfRange(split, csd.size)))
            } else setByteBuffer("csd-0", ByteBuffer.wrap(csd))
            setInteger(MediaFormat.KEY_MAX_INPUT_SIZE, AssistLink.MAX_PAYLOAD)
            if (AndroidPlatform.codecLowLatency && c.codecInfo.getCapabilitiesForType("video/avc")
                    .isFeatureSupported("low-latency")) setInteger("low-latency", 1)
        }
        c.setCallback(this, Handler(android.os.Looper.getMainLooper()))
        c.configure(format, surface, null, 0)
        c.start()
    }

    fun push(frame: ByteBuffer) {
        check(frames.size < 12)
        frames.addLast(frame)
        feed()
    }
    private fun feed() {
        val c = codec ?: return
        while (frames.isNotEmpty() && available.isNotEmpty()) {
            val index = available.removeFirst()
            val frame = frames.removeFirst()
            val size = frame.remaining()
            requireNotNull(c.getInputBuffer(index)).apply { clear(); put(frame) }
            pts = maxOf(pts + 1, System.nanoTime() / 1000)
            c.queueInputBuffer(index, 0, size, pts, 0)
        }
    }
    override fun onInputBufferAvailable(c: MediaCodec, index: Int) {
        if (codec !== c) return
        available.addLast(index)
        runCatching { feed() }.onFailure { failed() }
    }
    override fun onOutputBufferAvailable(c: MediaCodec, index: Int, info: MediaCodec.BufferInfo) {
        if (codec === c) runCatching { c.releaseOutputBuffer(index, true) }.onFailure { failed() }
    }
    override fun onError(c: MediaCodec, error: MediaCodec.CodecException) { if (codec === c) failed() }
    override fun onOutputFormatChanged(c: MediaCodec, format: MediaFormat) = Unit
    fun close() {
        val c = codec
        codec = null
        runCatching { c?.release() }
        frames.clear()
        available.clear()
    }
}
