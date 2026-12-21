package com.kingzcheung.xime.clipboard

import android.content.Context
import com.kingzcheung.xime.learning.LearningLessonClient
import com.kingzcheung.xime.plugin.core.lua.OfflineTranslateHostApi
import com.kingzcheung.xime.plugin.core.lua.OfflineTranslateListener
import com.kingzcheung.xime.settings.IncognitoState
import com.kingzcheung.xime.translate.OfflineTranslation
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.suspendCancellableCoroutine
import kotlinx.coroutines.withContext
import kotlinx.coroutines.withTimeoutOrNull

/** User-requested, non-sensitive clipboard text only; rendering never starts translation. */
object ClipboardTranslation {
    private val engine = ClipboardTranslationEngine(now = { android.os.SystemClock.elapsedRealtime() })
    internal fun eligible(text: String): Boolean = ClipboardTranslationPolicy.eligible(text)

    suspend fun translate(context: Context, text: String): String = withContext(Dispatchers.IO) {
        val app = context.applicationContext
        // Decide the backend only after the engine has obtained its turn and checked privacy.
        val local by lazy {
            text.none { it.isLetter() && it.code > 127 } &&
                OfflineTranslation.status(app, "en", "zh").state == OfflineTranslateHostApi.STATE_READY
        }
        engine.translate(text, allowed = { !IncognitoState.active }) { part ->
            if (local) {
                withTimeoutOrNull(30_000) {
                    suspendCancellableCoroutine<String> { continuation ->
                        if (!continuation.isActive) return@suspendCancellableCoroutine
                        val id = OfflineTranslation.translate(app, part, "en", "zh", object : OfflineTranslateListener {
                            override fun onDone(text: String) {
                                if (continuation.isActive) continuation.resumeWith(Result.success(text))
                            }
                            override fun onError(message: String) {
                                if (continuation.isActive) continuation.resumeWith(Result.failure(IllegalStateException("本地翻译暂不可用")))
                            }
                        }, channel = "clipboard-learning")
                        continuation.invokeOnCancellation { OfflineTranslation.cancel(id) }
                    }
                } ?: error("本地翻译超时，请稍后重试")
            } else LearningLessonClient(app).translateToChinese(part)
        }
    }
}
