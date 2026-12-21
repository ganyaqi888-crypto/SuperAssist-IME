package com.kingzcheung.xime.clipboard

import android.content.Context
import android.net.Uri
import com.kingzcheung.xime.library.LibraryStore
import com.kingzcheung.xime.library.LibrarySync
import com.kingzcheung.xime.settings.IncognitoState
import com.kingzcheung.xime.settings.SettingsPreferences
import kotlinx.coroutines.*
import kotlinx.coroutines.channels.Channel

/** Bounded queue: clipboard callbacks never copy files or wait for the network. */
object ClipboardAttachmentCapture {
    private data class Copy(val context: Context, val uri: Uri, val timestamp: Long, val privacyEpoch: Long)
    private val queue = Channel<Copy>(4)
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
    private fun allowed(context: Context) = !SettingsPreferences.isIncognito(context) &&
        !IncognitoState.active && !IncognitoState.passwordField && !IncognitoState.clipboardSearch &&
        context.getSharedPreferences("clipboard_archive", 0).getBoolean("capture", false)
    init {
        scope.launch {
            val seen = linkedSetOf<String>()
            for (copy in queue) {
                if (!allowed(copy.context) || copy.privacyEpoch != IncognitoState.lastPrivacyChangeAt) continue
                val key = "${copy.timestamp}|${copy.uri}"
                val prefs=copy.context.getSharedPreferences("clipboard_archive",0)
                val persisted=prefs.getStringSet("captured_keys",emptySet()).orEmpty()
                if (key in seen || key in persisted) continue
                val store = LibraryStore.clipboard(copy.context)
                try {
                    com.kingzcheung.xime.library.LanTiming.record(copy.context,"import_start")
                    val imported=store.import(copy.uri, "", allowed = { allowed(copy.context) && copy.privacyEpoch == IncognitoState.lastPrivacyChangeAt }, deduplicate = true)
                    com.kingzcheung.xime.library.LanTiming.record(copy.context,"import_complete",imported.hash)
                    seen.add(key)
                    while (seen.size > 128) seen.remove(seen.first())
                    prefs.edit().putStringSet("captured_keys",(persisted + key).sortedByDescending { it.substringBefore('|').toLongOrNull() ?: 0 }.take(512).toSet()).apply()
                    LibrarySync.auto(store)
                } catch (e: CancellationException) { throw e }
                  catch (_: Exception) { store.status.value = "附件未保存：访问权限已失效、队列已满或文件超过限制，可在附件区手动添加" }
            }
        }
    }
    fun capture(context: Context, uris: List<Uri>, timestamp: Long) {
        if (!allowed(context)) return
        for (uri in uris.distinct().take(4).filter { it.scheme == "content" }) {
            if (queue.trySend(Copy(context.applicationContext, uri, timestamp, IncognitoState.lastPrivacyChangeAt)).isFailure)
                scope.launch { LibraryStore.clipboard(context).status.value = "附件正在保存，部分未入队的附件请在附件区手动添加" }
        }
    }
}
