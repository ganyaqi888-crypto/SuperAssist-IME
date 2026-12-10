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
    private val main = Handler(Looper.getMainLooper())
    private val epoch = AtomicLong()
    private val audioLock = Any()
    private var engine: OfflineTts? = null
    private var idle: ScheduledFuture<*>? = null
    private var player: AudioTrack? = null
    private val audioManager = app.getSystemService(Context.AUDIO_SERVICE) as AudioManager
    @Volatile private var closed = false
    private fun tell(text: String) = main.post { if (!closed) notice(text) }

    fun stop() {
        epoch.incrementAndGet()
        synchronized(audioLock) { runCatching { player?.pause(); player?.flush() } }
    }
    fun speak(text: String) {
        if (closed || text.isBlank()) return
        stop()
        val ticket = epoch.get()
        idle?.cancel(false)
        worker.execute {
            if (ticket != epoch.get() || closed) return@execute
            var track: AudioTrack? = null
            var focus: AudioFocusRequest? = null
            try {
                val folder = File(app.filesDir, "models/kokoro-multi-lang-v1_0")
                check(File(folder,"model.onnx").isFile && File(folder,"voices.bin").isFile) { "尚未安装自然英语语音模型" }
                if (engine == null) {
                    tell("正在加载本地自然英语声音…")
                    fun path(name: String) = File(folder,name).absolutePath
                    engine = OfflineTts(config = OfflineTtsConfig(model = OfflineTtsModelConfig(
                        kokoro = OfflineTtsKokoroModelConfig(model=path("model.onnx"), voices=path("voices.bin"),
                            tokens=path("tokens.txt"), dataDir=path("espeak-ng-data"),
                            lexicon=path("lexicon-us-en.txt"), lang="en-us"), numThreads=2, debug=false, provider="cpu"),
                        maxNumSentences=1))
                }
                if (ticket != epoch.get() || closed) return@execute
                val begin = android.os.SystemClock.elapsedRealtime()
                // Speaker 3 is af_heart in the official Kokoro v1.0 speaker map.
                // JNI looks up invoke(float[]) returning boxed Integer. An explicit
                // Function1 class retains that method; Kotlin indy lambdas only expose
                // the erased invoke(Object), which aborts inside the native callback.
                val callback = object : (FloatArray) -> Int {
                    override fun invoke(samples: FloatArray): Int =
                        if (ticket == epoch.get() && !closed) 1 else 0
                }
                val audio = engine!!.generateWithCallback(text.take(1600), sid=3, speed=.95f, callback=callback)
                if (ticket != epoch.get() || closed) return@execute
                check(audio.samples.isNotEmpty() && audio.samples.all { it.isFinite() }) { "自然语音合成失败" }
                Log.i("CyimeNeuralTts", "generated frames=${audio.samples.size} rate=${audio.sampleRate} ms=${android.os.SystemClock.elapsedRealtime()-begin} voice=af_heart")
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
                var written=0
                while (written<audio.samples.size && ticket==epoch.get() && !closed) {
                    val n=track.write(audio.samples,written,minOf(2048,audio.samples.size-written),AudioTrack.WRITE_NON_BLOCKING)
                    check(n>=0) { "英语音频播放失败" }
                    if (n==0) Thread.sleep(10) else written+=n
                }
                val deadline=android.os.SystemClock.elapsedRealtime()+audio.samples.size*1000L/audio.sampleRate+2000
                while(ticket==epoch.get() && !closed && track.playbackHeadPosition<written && android.os.SystemClock.elapsedRealtime()<deadline) Thread.sleep(20)
                if (ticket==epoch.get() && !closed) Log.i("CyimeNeuralTts", "completed frames=$written")
            } catch (e: Exception) { if(ticket==epoch.get() && !closed) tell(e.message ?: "自然英语朗读失败") }
              catch (e: LinkageError) { if(ticket==epoch.get() && !closed) tell("此安装包不支持本地神经语音") }
            finally {
                synchronized(audioLock) { runCatching { track?.stop(); track?.release() }; if(player===track) player=null }
                focus?.let { audioManager.abandonAudioFocusRequest(it) }
                if (!closed) idle=worker.schedule({ engine?.release(); engine=null },60,TimeUnit.SECONDS)
            }
        }
    }
    fun close() { if(closed) return; closed=true; stop(); idle?.cancel(false); worker.execute { engine?.release(); engine=null }; worker.shutdown() }
}
