package com.kingzcheung.xime.learning

import android.content.Context
import android.media.*
import android.os.Handler
import android.os.Looper
import android.util.Log
import com.k2fsa.sherpa.onnx.*
import java.io.File
import java.util.concurrent.Executors
import java.util.concurrent.ScheduledFuture
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicLong

/** One local neural model. Native synthesis and release stay on one worker; no network or saved utterances. */
internal class NeuralEnglishSpeaker(context: Context, private val notice: (String) -> Unit) {
    private val app = context.applicationContext
    private val worker = Executors.newSingleThreadScheduledExecutor()
    // AudioTrack can block for the duration of a sentence. Let the single native
    // worker synthesize exactly one following segment while this track drains.
    private val playback = Executors.newSingleThreadExecutor()
    private val main = Handler(Looper.getMainLooper())
    private val epoch = AtomicLong()
    private val audioLock = Any()
    private var engine: OfflineTts? = null
    private var idle: ScheduledFuture<*>? = null
    private var player: AudioTrack? = null
    private val audioManager = app.getSystemService(Context.AUDIO_SERVICE) as AudioManager
    @Volatile private var closed = false
    private fun tell(text: String) = main.post { if (!closed) notice(text) }

    private val primed = OpeningAudio<GeneratedAudio>()
    private val prepareEpoch = AtomicLong()
    private fun generate(part: String, speed: Float, valid: () -> Boolean): GeneratedAudio {
        val folder = File(app.filesDir, "models/kokoro-multi-lang-v1_0")
        check(File(folder,"model.onnx").isFile && File(folder,"voices.bin").isFile) { "尚未安装自然英语语音模型" }
        if (engine == null) {
            fun path(name: String) = File(folder,name).absolutePath
            engine = OfflineTts(config = OfflineTtsConfig(model = OfflineTtsModelConfig(
                kokoro = OfflineTtsKokoroModelConfig(model=path("model.onnx"), voices=path("voices.bin"),
                    tokens=path("tokens.txt"), dataDir=path("espeak-ng-data"),
                    lexicon=path("lexicon-us-en.txt"), lang="en-us"), numThreads=2, debug=false, provider="cpu"),
                maxNumSentences=1))
        }

        // JNI calls the boxed invoke(float[]) signature.
        val callback = object : (FloatArray) -> Int {
            override fun invoke(samples: FloatArray): Int = if (valid()) 1 else 0
        }
        return engine!!.generateWithCallback(part, sid=3,
            speed=.95f * (speed.takeIf { it.isFinite() && it in (1f/3f)..1f } ?: 1f), callback=callback)
    }
    @Synchronized private fun releaseLater() {
        if (closed) return
        idle?.cancel(false)
        idle = worker.schedule({ engine?.release(); engine = null }, 40, TimeUnit.SECONDS)
    }
    fun prepare(text: String, speed: Float) {
        if (closed) return
        val token = prepareEpoch.incrementAndGet()
        val playbackToken = epoch.get()
        worker.schedule({
            fun valid() = !closed && token == prepareEpoch.get()
            if (!valid() || playbackToken != epoch.get()) return@schedule
            try {
                for (part in MessageTranslation.audioParts(text).take(2)) {
                    if (!valid() || playbackToken != epoch.get() || part.length > 64) break
                    if (primed.read(part,speed) != null) continue
                    val audio = generate(part, speed, ::valid)
                    if (valid() && audio.samples.isNotEmpty()) primed.store(part,speed,audio)
                }
            } catch (_: Exception) { } catch (_: LinkageError) { }
            finally { releaseLater() }
        }, 150, TimeUnit.MILLISECONDS)
    }
    fun stop(keepOpening: Boolean = false) {
        prepareEpoch.incrementAndGet()
        if (!closed && !keepOpening) worker.execute { primed.clear() }
        interruptPlayback()
    }
    private fun interruptPlayback() {
        epoch.incrementAndGet()
        synchronized(audioLock) { runCatching { player?.pause(); player?.flush() } }
    }
    fun speak(text: String, speed: Float = 1f) {
        if (closed || text.isBlank()) return
        interruptPlayback()
        val ticket = epoch.get()
        idle?.cancel(false)
        val begin = android.os.SystemClock.elapsedRealtime()
        playback.execute {
            if (ticket != epoch.get() || closed) return@execute
            var track: AudioTrack? = null
            var focus: AudioFocusRequest? = null
            try {
                val segments = MessageTranslation.audioParts(text).iterator()
                fun valid() = ticket == epoch.get() && !closed
                fun request(part: String, opening: Boolean) = worker.submit<GeneratedAudio?> {
                    if (!valid()) return@submit null
                    val ready = primed.read(part, speed)
                    if (ready != null) return@submit ready
                    val clip = generate(part, speed, ::valid)
                    if (!valid()) return@submit null
                    if (opening && clip.samples.isNotEmpty()) primed.store(part, speed, clip)
                    clip
                }
                if (!segments.hasNext()) return@execute
                var audio = request(segments.next(), true).get() ?: return@execute
                if (!valid()) return@execute
                val rate = audio.sampleRate
                check(audio.samples.isNotEmpty() && rate > 0) { "自然语音合成失败" }
                val attributes = AudioAttributes.Builder().setUsage(AudioAttributes.USAGE_ASSISTANCE_ACCESSIBILITY)
                    .setContentType(AudioAttributes.CONTENT_TYPE_SPEECH).build()
                focus = AudioFocusRequest.Builder(AudioManager.AUDIOFOCUS_GAIN_TRANSIENT_MAY_DUCK)
                    .setAudioAttributes(attributes).setOnAudioFocusChangeListener { state ->
                        if (state == AudioManager.AUDIOFOCUS_LOSS || state == AudioManager.AUDIOFOCUS_LOSS_TRANSIENT) stop()
                    }.build()
                check(audioManager.requestAudioFocus(focus) == AudioManager.AUDIOFOCUS_REQUEST_GRANTED) { "当前音频正在被其他应用占用" }
                track = AudioTrack.Builder().setAudioAttributes(attributes)
                    .setAudioFormat(AudioFormat.Builder().setEncoding(AudioFormat.ENCODING_PCM_FLOAT)
                        .setSampleRate(audio.sampleRate).setChannelMask(AudioFormat.CHANNEL_OUT_MONO).build())
                    .setBufferSizeInBytes(maxOf(16384, AudioTrack.getMinBufferSize(audio.sampleRate, AudioFormat.CHANNEL_OUT_MONO, AudioFormat.ENCODING_PCM_FLOAT)))
                    .setTransferMode(AudioTrack.MODE_STREAM).build()
                synchronized(audioLock) { player=track; if (ticket == epoch.get()) track.play() }
                var total = 0L
                while (ticket == epoch.get() && !closed) {
                    check(audio.sampleRate == rate && audio.samples.isNotEmpty() && audio.samples.all { it.isFinite() }) { "自然语音合成失败" }
                    val next = if (segments.hasNext()) request(segments.next(), total == 0L) else null
                    var written = 0
                    var stalled = 0
                    while (written < audio.samples.size && ticket == epoch.get() && !closed) {
                        val n = track.write(audio.samples, written, minOf(2048, audio.samples.size-written), AudioTrack.WRITE_NON_BLOCKING)
                        check(n >= 0 && stalled < 250) { "英语音频播放失败" }
                        if (n == 0) { Thread.sleep(8); stalled++ } else {
                            if (total == 0L) Log.i("CyimeNeuralTts", "first_write_ms=" + (android.os.SystemClock.elapsedRealtime()-begin))
                            written += n
                            total += n
                            stalled = 0
                        }
                    }
                    if (!valid() || next == null) break
                    audio = next.get() ?: break
                }
                if (valid()) Log.i("CyimeNeuralTts", "underruns=" + track.underrunCount)
                val deadline = android.os.SystemClock.elapsedRealtime() + 3000
                while (ticket == epoch.get() && !closed && track.playbackHeadPosition.toLong() < total &&
                    android.os.SystemClock.elapsedRealtime() < deadline) Thread.sleep(15)
            } catch (e: Exception) { if(ticket==epoch.get() && !closed) tell(e.message ?: "自然英语朗读失败") }
              catch (e: LinkageError) { if(ticket==epoch.get() && !closed) tell("此安装包不支持本地神经语音") }
            finally {
                synchronized(audioLock) { runCatching { track?.stop(); track?.release() }; if(player===track) player=null }
                focus?.let { audioManager.abandonAudioFocusRequest(it) }
                releaseLater()
            }
        }
    }
    @Synchronized fun close() {
        if (closed) return
        closed = true
        stop()
        idle?.cancel(false)
        playback.shutdown()
        worker.execute { primed.clear(); engine?.release(); engine=null }
        worker.shutdown()
    }
}
