package com.kingzcheung.xime.service

import android.content.Context
import androidx.annotation.WorkerThread
import com.kingzcheung.xime.rime.RimeEngine
import com.kingzcheung.xime.settings.PersonalDictManager
import com.kingzcheung.xime.settings.CellDictionaryStore
import com.kingzcheung.xime.settings.IncognitoState
import com.kingzcheung.xime.settings.SettingsPreferences
import com.kingzcheung.xime.speech.VoiceWords
import java.io.File
import java.util.concurrent.atomic.AtomicBoolean

/**
 * 主进程把语音要参考的用户词写到 files/[VoiceWords.USER_FILE]（每行一个词，重要的在前）：我的短语、个人词库，
 * 再接用户词库里选过至少两次的词（最近用过的在前）。:asr 进程加载识别模型时读它（[VoiceWords.forFiles]）。
 * 开始语音时检查，超过 [REFRESH_MS] 没更新就在后台线程重写一次；这次会话照旧用已有的文件，下一次加载模型用新的。
 * 只在本机，不上传；密码框、无痕模式本来就不进用户词库。
 */
internal object VoiceUserWords {
    private const val REFRESH_MS = 10 * 60 * 1000L
    private var refreshedAt = 0L
    private var sourceVersion = ""
    private val running = AtomicBoolean(false)

    fun refreshIfStale(context: Context) {
        val app = context.applicationContext ?: return
        if (IncognitoState.active || app.filesDir == null) return
        if (!running.compareAndSet(false, true)) return
        Thread({
            try { refresh(app) } catch (_: Throwable) { } finally { running.set(false) }
        }, "VoiceUserWords").apply { isDaemon = true; priority = Thread.MIN_PRIORITY }.start()
    }

    @WorkerThread
    fun refresh(context: Context) {
        val engine = RimeEngine.getInstance()
        val schema = runCatching { engine.getCurrentSchema() }.getOrDefault("")
        if (IncognitoState.active) return
        val privacyEpoch = IncognitoState.lastPrivacyChangeAt
        val rules = if (SettingsPreferences.isSttCorrections(context)) SettingsPreferences.getSttCorrectionsText(context) else ""
        val file = File(context.filesDir, VoiceWords.USER_FILE)
        val sources = buildList {
            add(PersonalDictManager.getCustomPhraseFile(context))
            if (schema.isNotEmpty()) {
                add(PersonalDictManager.getCustomPhraseFile(context, schema))
                add(PersonalDictManager.resolvePersonalDictFile(com.kingzcheung.xime.settings.SchemaManager.getRimeDir(context), schema))
            }
        }
        val version = "$schema:${rules.hashCode()}:" + sources.joinToString { "${it.lastModified()}:${it.length()}" }
        val now = android.os.SystemClock.elapsedRealtime()
        if (file.isFile && version == sourceVersion && now - refreshedAt in 0 until REFRESH_MS) return
        val own = buildList {
            rules.lineSequence().mapNotNull(VoiceCorrections::parseLine).associate { it }.values.forEach { add(it) }
            PersonalDictManager.loadCustomPhrases(context).forEach { add(it.word) }
            if (schema.isNotEmpty()) {
                PersonalDictManager.loadCustomPhrases(context, schema).forEach { add(it.word) }
                runCatching { PersonalDictManager.loadEntries(context, schema) }.getOrDefault(emptyList()).forEach { add(it.word) }
            }
        }
        val raw = File(context.cacheDir, "voice_userdb.txt")
        val learned = try {
            if (engine.exportUserDict(raw.path)) raw.useLines(Charsets.UTF_8) { VoiceWords.learnedWords(it) } else null
        } finally { raw.delete() }
        // 用户词库暂时读不到（引擎在部署）时不覆盖已有文件，下次再试。
        if (learned == null && File(context.filesDir, VoiceWords.USER_FILE).isFile) return
        if (IncognitoState.active || IncognitoState.lastPrivacyChangeAt != privacyEpoch) return
        CellDictionaryStore.writeAtomic(file, VoiceWords.snapshot(own, learned.orEmpty()))
        if (learned != null) {
            refreshedAt = now
            sourceVersion = version
        }
    }
}
