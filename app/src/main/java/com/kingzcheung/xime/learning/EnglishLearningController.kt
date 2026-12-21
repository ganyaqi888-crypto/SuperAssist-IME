package com.kingzcheung.xime.learning

import android.text.InputType
import com.kingzcheung.xime.service.inputTarget
import android.view.inputmethod.EditorInfo
import com.kingzcheung.xime.service.VoiceContext
import android.text.Spannable
import android.view.inputmethod.BaseInputConnection
import android.view.inputmethod.ExtractedTextRequest
import android.view.inputmethod.InputConnection
import android.widget.Toast
import androidx.compose.runtime.mutableStateOf
import com.kingzcheung.xime.service.XimeInputMethodService
import com.kingzcheung.xime.settings.IncognitoState
import com.kingzcheung.xime.settings.SettingsPreferences
import com.kingzcheung.xime.plugin.core.lua.OfflineTranslateListener
import com.kingzcheung.xime.translate.OfflineTranslation
import kotlinx.coroutines.*
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import java.util.Locale

data class LearningResult(val source: String = "", val translation: String = "", val pending: Boolean = false,
    val error: String = "", val progress: Int = 0, val reverse: Boolean = false,
    val corrected: String = "", val reviewing: Boolean = false, val reviewed: Boolean = false, val manual: Boolean = false) {
    val referenceOnly get() = translation.isNotBlank() && !reviewed && (pending || error.isNotEmpty())
    val ready get() = !pending && error.isEmpty() && translation.isNotBlank()
    val english get() = if (!ready) "" else if (reverse) source else translation
}

/** Owns one editor session; sends only on an explicit long press. Never simulates Enter. */
class EnglishLearningController internal constructor(private val service: XimeInputMethodService) {
    val result = mutableStateOf(LearningResult())
    val phonicsExpanded = mutableStateOf(false)
    val lesson = mutableStateOf<LearningLesson.Lesson?>(null)
    val lessonLoading = mutableStateOf(false)
    val lessonEnglish = mutableStateOf("")
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
    private val lessonClient = LearningLessonClient(service)
    private var lessonJob: Job? = null
    private var lessonGeneration = 0L
    private var job: Job? = null
    private var refreshProbe: Job? = null
    private val captureLock = Mutex()
    private var generation = 0L
    private val refreshGuard = LearningRefreshGuard()
    private var snapshot: LearningText? = null
    private var connection: InputConnection? = null
    private var composingStart = -1
    private var composingEnd = -1
    private val speech = NeuralEnglishSpeaker(service) { toast(it) }
    fun speechSpeed(): EnglishSpeechSpeed = EnglishSpeechSpeed.fromId(
        SettingsPreferences.getPrefsPublic(service).getString(EnglishSpeechSpeed.KEY, null))
    fun setSpeechSpeed(speed: EnglishSpeechSpeed) {
        speech.stop()
        SettingsPreferences.getPrefsPublic(service).edit().putString(EnglishSpeechSpeed.KEY, speed.id).apply()
    }
    private val cache = object : LinkedHashMap<String, LearningResult>(32, .75f, true) {
        override fun removeEldestEntry(eldest: MutableMap.MutableEntry<String, LearningResult>?) = size > 64
    }
    private val parts = object : LinkedHashMap<String, String>(128, .75f, true) {
        override fun removeEldestEntry(eldest: MutableMap.MutableEntry<String, String>?) = size > 256
    }
    private fun enabled() = SettingsPreferences.getPrefsPublic(service).getBoolean("english_learning_enabled", false) &&
        !IncognitoState.active && !service.isSecretEditor() && service.isInputViewShown &&
        !service.isTerminalEditor() && !service.uiState.value.inputTarget.isInternal &&
        SettingsPreferences.candidateCommentContent(service) != com.kingzcheung.xime.settings.CandidateCommentContent.PINYIN &&
        service.keyboardViewModel.page.value is com.kingzcheung.xime.keyboard.KeyboardPage.Main &&
        service.uiState.value.toolPanelPluginId.isEmpty()

    fun selectionChanged(start: Int, end: Int) { composingStart = start; composingEnd = end; refresh() }

    private suspend fun capture(requireSource: Boolean = true): Pair<LearningText, InputConnection>? {
        if (!enabled()) return null
        val ic = service.currentInputConnection ?: return null
        val session = service.uiState.value.inputSessionId
        val candidates = service.candidateState.value
        val savedStart = composingStart
        val savedEnd = composingEnd
        // InputConnection can wait for an unresponsive host. Never block the keyboard UI.
        val e = captureLock.withLock { withContext(Dispatchers.IO) { runCatching { ic.getExtractedText(ExtractedTextRequest().apply {
            hintMaxChars = MessageTranslation.MAX_SOURCE + 1; hintMaxLines = 20_000; flags = if (candidates.isComposing) InputConnection.GET_TEXT_WITH_STYLES else 0
        }, 0) }.getOrNull() } } ?: return null
        if (!enabled() || service.currentInputConnection !== ic ||
            service.uiState.value.inputSessionId != session || service.candidateState.value != candidates ||
            composingStart != savedStart || composingEnd != savedEnd) return null
        if (e.startOffset != 0 || e.partialStartOffset >= 0 || e.text == null || e.text.length > MessageTranslation.MAX_SOURCE ||
            e.selectionStart !in 0..e.text.length || e.selectionEnd !in 0..e.text.length) return null
        val cs = service.candidateState.value
        val first = if (cs.isComposing && !cs.showsCalculator && !service.uiState.value.isAsciiMode && !service.uiState.value.inputProfile.typesLettersDirectly) cs.candidates.firstOrNull().orEmpty() else ""
        val styled = e.text as? Spannable
        val spanStart = styled?.let { BaseInputConnection.getComposingSpanStart(it) } ?: -1
        val spanEnd = styled?.let { BaseInputConnection.getComposingSpanEnd(it) } ?: -1
        val start = when { spanStart >= 0 -> spanStart; composingStart >= 0 -> composingStart; else -> e.selectionStart }
        val end = when { spanEnd >= 0 -> spanEnd; composingEnd >= start -> composingEnd; else -> e.selectionEnd }
        val value = LearningText(e.text.toString(), e.selectionStart, e.selectionEnd, start, end, first,
            cs.inputText, service.uiState.value.inputSessionId)
        return (value to ic).takeIf { !requireSource || value.source() != null }
    }

    /** Repeated callbacks must not erase a lesson or cancel an identical in-flight request.
     * force is reserved for an explicit retry; ordinary unchanged callbacks never retry failures. */
    fun refresh(force: Boolean = false) {
        refreshProbe?.cancel()
        refreshProbe = scope.launch {
            if (enabled() && !force) delay(75)
            refreshAfterProbe(force)
        }
    }
    private suspend fun refreshAfterProbe(force: Boolean) {
        val active = enabled()
        val observed = if (active) capture(requireSource = false) else null
        if (!refreshGuard.shouldRefresh(active, observed?.first, observed?.second, force)) return
        clearLesson()
        generation++
        val epoch = generation
        job?.cancel()
        speech.stop(keepOpening = active && observed != null && observed.second === connection &&
            observed.first.session == snapshot?.session)
        snapshot = null; connection = null; result.value = LearningResult()
        val (owner, ic) = observed ?: return
        val sameSession = previousSession == owner.session && previousConnection === ic
        if (!sameSession) {
            cache.clear()
            synchronized(parts) { parts.clear() }
            previousSession = owner.session
            previousConnection = ic
            originalText = if (service.currentInputEditorInfo?.initialSelStart == 0 && owner.selectionStart > 0) "" else owner.raw
        }
        job = scope.launch {
            val began = android.os.SystemClock.elapsedRealtime()
            fun timing(stage: String) {
                android.util.Log.d("CyDraft", stage + " ms=" + (android.os.SystemClock.elapsedRealtime() - began))
            }
            val source = withContext(Dispatchers.Default) { owner.source() } ?: return@launch
            val reverse = withContext(Dispatchers.Default) { DraftTranslation.reverse(source) }
            val manual = withContext(Dispatchers.Default) { BusinessGuard.manual(source) }
            val initial = LearningResult(source = source, manual = manual, reverse = reverse, pending = true)
            snapshot = owner
            connection = ic
            val auto = DraftConsent.enabled(service)
            val existing = auto && !force && owner.raw == originalText && owner.candidate.isEmpty()
            val key = (if (auto) "ai:" else "local:") + source
            suspend fun current(): Boolean = epoch == generation && enabled() && service.currentInputConnection === ic &&
                capture()?.first == owner && epoch == generation && auto == DraftConsent.enabled(service)
            suspend fun publish(text: String, reviewed: Boolean, corrected: String = "") {
                if (!current()) return
                val ready = initial.copy(translation = text, pending = false, reviewed = reviewed,
                    corrected = corrected.takeIf { !reverse && it != source }.orEmpty())
                if (source.length <= 2048) cache[key] = ready
                timing(if (reviewed) "review" else "local")
                result.value = ready
                speech.prepare(ready.english, speechSpeed().multiplier)
            }
            if (!force) cache[key]?.let { publish(it.translation, auto, it.corrected); return@launch }
            result.value = initial
            if (!reverse && !existing) {
                VoiceContext.warm(service)
                launch correction@{
                    if (source.length > 2048) delay(400)
                    // A first-use index may still be warming. Never stall the local preview or the network.
                    if (!VoiceContext.ready()) withTimeoutOrNull(2000L) {
                        while (!VoiceContext.ready()) delay(50)
                    }
                    if (!VoiceContext.ready()) return@correction
                    val suggestion = withContext(Dispatchers.Default) {
                        DraftTranslation.localCorrection(source) { VoiceContext.finish(it) }
                    }
                    if (epoch == generation && !result.value.reviewed) {
                        timing("localCheck")
                        if (suggestion.isNotEmpty() && current() && !result.value.reviewed)
                            result.value = result.value.copy(corrected = suggestion)
                    }
                }
            }
            val preview = launch {
                try {
                    val text = withContext(Dispatchers.Default) {
                        val tail = source.takeLast(112).dropWhile { it.isLowSurrogate() }
                        offline(tail, reverse, true) {}
                    }
                    if (epoch == generation && result.value.pending && text.isNotBlank() &&
                        withContext(Dispatchers.Default) { MessageTranslation.plausible(source.takeLast(112), text, reverse) } &&
                        epoch == generation && result.value.pending) {
                        result.value = result.value.copy(translation = text)
                    }
                } catch (e: CancellationException) { throw e }
                catch (_: Exception) { /* An absent local model does not disable AI review. */ }
            }
            delay(DraftTranslation.quietMs(source, force))
            if (!current()) { preview.cancel(); return@launch }
            fun progress(pct: Int) {
                if (source.length > 256) scope.launch {
                    if (epoch == generation && result.value.pending) result.value = result.value.copy(progress = pct)
                }
            }
            suspend fun unavailable(reason: String) {
                // Offline translation stays read-only. Chinese edits require explicit acceptance.
                if (auto && preview.isActive && reason.startsWith("离线")) {
                    if (current()) result.value = result.value.copy(error = reason, reviewing = false)
                    withTimeoutOrNull(5000L) { preview.join() }
                } else if (auto && preview.isActive) withTimeoutOrNull(1700L) { preview.join() }
                if (current()) result.value = result.value.copy(pending = false, reviewing = false, error = reason)
            }
            try {
                if (existing) {
                    result.value = initial.copy(pending = false, error = "已有草稿，点按校译全文")
                    return@launch
                }
                if (auto) {
                    val safe = withContext(Dispatchers.Default) { DraftTranslation.safeForCloud(source) }
                    if (!safe || !maySend()) {
                        result.value = initial.copy(pending = false, error = "隐私保护，未发送草稿")
                        return@launch
                    }
                    if (!withContext(Dispatchers.IO) { online() }) {
                        timing("offline")
                        unavailable("离线，仅本地处理，联网后点按重试")
                        return@launch
                    }
                    if (!current() || !maySend()) return@launch
                    result.value = result.value.copy(reviewing = true)
                    val final = withContext(Dispatchers.Default) {
                        DraftTranslation.review(source, reverse, ::progress) { part ->
                            lessonClient.translateDraft(part, reverse) {
                                withContext(Dispatchers.Main.immediate) { current() && maySend() }
                            }
                        }
                    }
                    if (maySend()) publish(final.translation, true, final.corrected)
                } else {
                    preview.cancelAndJoin()
                    val final = withContext(Dispatchers.Default) { offline(source, reverse, false, ::progress) }
                    check(final.isNotBlank()) { "离线翻译没有结果" }
                    publish(final, false, result.value.corrected)
                }
            } catch (e: TimeoutCancellationException) {
                unavailable("翻译超时，点按重试")
            } catch (e: CancellationException) { throw e }
            catch (e: Exception) {
                if (epoch == generation) {
                    val msg = when (e) {
                        is LearningLessonClient.Failure, is IllegalStateException -> e.message?.replace("讲解", "校译")
                        else -> null
                    }
                    unavailable(msg ?: "翻译暂不可用，点按重试")
                }
            } finally { preview.cancel() }
        }
    }

    private var previousSession: Long? = null
    private var previousConnection: InputConnection? = null
    private var originalText: String? = null

    private fun online(): Boolean = try {
        val cm = service.getSystemService(android.net.ConnectivityManager::class.java)
        cm?.getNetworkCapabilities(cm.activeNetwork)?.hasCapability(
            android.net.NetworkCapabilities.NET_CAPABILITY_INTERNET) == true
    } catch (_: SecurityException) { false }

    private fun maySend(): Boolean {
        val info = service.currentInputEditorInfo ?: return false
        val type = info.inputType
        if (type and InputType.TYPE_MASK_CLASS != InputType.TYPE_CLASS_TEXT ||
            info.imeOptions and EditorInfo.IME_FLAG_NO_PERSONALIZED_LEARNING != 0 ||
            type and InputType.TYPE_MASK_VARIATION in setOf(InputType.TYPE_TEXT_VARIATION_URI,
                InputType.TYPE_TEXT_VARIATION_EMAIL_ADDRESS, InputType.TYPE_TEXT_VARIATION_WEB_EMAIL_ADDRESS,
                InputType.TYPE_TEXT_VARIATION_PERSON_NAME, InputType.TYPE_TEXT_VARIATION_POSTAL_ADDRESS)) return false
        return enabled() && DraftConsent.enabled(service) && !SensitiveLearning.contextBlocked() &&
            !service.uiState.value.isVoiceMode && !service.uiState.value.toolPanelInputFocused
    }

    private suspend fun offline(source: String, reverse: Boolean, preview: Boolean, progress: (Int) -> Unit): String =
        MessageTranslation.translate(source, progress, reverse) { raw ->
            val part = if (reverse) raw else VoiceContext.finish(raw)
            val key = reverse.toString() + part
            val cached = if (preview) synchronized(parts) { parts[key] } else null
            cached ?: withTimeout(20_000) {
                suspendCancellableCoroutine<String> { continuation ->
                    val id = OfflineTranslation.translate(service, part, if (reverse) "en" else "zh",
                        if (reverse) "zh" else "en", object : OfflineTranslateListener {
                            override fun onDone(text: String) { continuation.resumeWith(Result.success(text.trim())) }
                            override fun onError(message: String) { continuation.resumeWith(Result.failure(IllegalStateException(message))) }
                        }, channel = "english-learning")
                    continuation.invokeOnCancellation { OfflineTranslation.cancel(id) }
                }
            }.also { value ->
                currentCoroutineContext().ensureActive()
                if (MessageTranslation.plausible(part, value, reverse)) synchronized(parts) { parts[key] = value }
            }
        }

    /** Explicit double tap on English: revalidate immediately, replace exactly this editor. */
    fun replace(send: Boolean = false, chinese: Boolean = false, displayed: LearningResult = result.value) {
        scope.launch { if (result.value === displayed) replaceChecked(send && !chinese, chinese) }
    }
    private suspend fun replaceChecked(send: Boolean, chinese: Boolean) {
        val owner = snapshot ?: return
        val ic = connection ?: return
        val ready = result.value.takeIf { if (chinese) it.corrected.isNotBlank() else it.ready } ?: return
        val english = if (chinese) ready.corrected.takeIf { it.isNotBlank() } ?: return else ready.translation
        if (result.value !== ready || !enabled() || capture()?.first != owner || service.currentInputConnection !== ic) { refresh(); return }
        service.keyRouter.postRimeJob("learning-replace") {
            val accepted = withContext(Dispatchers.Main) {
                if (result.value !== ready || !enabled() || capture()?.first != owner || service.currentInputConnection !== ic) false
                else {
                    ic.beginBatchEdit()
                    try {
                        ic.finishComposingText()
                        if (!ic.setSelection(0, owner.raw.length)) false
                        else ic.commitText(english, 1).also { ok ->
                            if (!ok) ic.setSelection(owner.selectionStart, owner.selectionEnd)
                        }
                    } finally { ic.endBatchEdit() }
                }
            }
            if (accepted) {
                service.rimeEngine.clearQueuedComposition()
                service.rimeEngine.clearQueuedT9Composition()
                withContext(Dispatchers.Main) {
                    if (service.uiState.value.inputSessionId == owner.session && service.currentInputConnection === ic) {
                        service.t9PartialSegments.clear()
                        service.keyboardCallbacks?.onT9CompositionCleared?.invoke()
                        service.candidateState.value = com.kingzcheung.xime.service.CandidateState()
                        reset()
                        if (chinese && ready.reviewed && english.length <= 2048) {
                            originalText = english
                            previousSession = owner.session
                            previousConnection = ic
                            cache["ai:" + english] = ready.copy(source = english, corrected = "")
                            refresh()
                        }
                        if (send && !ready.manual && english.length <= 2048 && ic.getExtractedText(ExtractedTextRequest(), 0)?.text?.toString() == english) {
                            val editor = service.currentInputEditorInfo
                            val canSend = editor != null &&
                                (editor.imeOptions and android.view.inputmethod.EditorInfo.IME_MASK_ACTION) == android.view.inputmethod.EditorInfo.IME_ACTION_SEND
                            if (!canSend || !ic.performEditorAction(android.view.inputmethod.EditorInfo.IME_ACTION_SEND)) {
                                toast("译文已填入，请点击应用的发送按钮")
                            }
                        }
                    }
                }
            }
        }
    }

    fun speak(word: String? = null) { scope.launch { speakChecked(word) } }
    private suspend fun speakChecked(word: String?) {
        val owner = snapshot ?: return
        if (capture()?.first != owner || snapshot != owner || connection !== service.currentInputConnection) return
        val text = word ?: result.value.english
        if (text.isNotBlank()) speech.speak(text, speechSpeed().multiplier)
    }
    /** Idle demo is listen-only: it never supplies a replacement snapshot. */
    fun speakExample(word: String? = null) {
        val value = result.value
        if (enabled() && value.english.isEmpty() && !value.pending && value.error.isEmpty()) {
            if (word == null || Phonics.words(InlinePronunciation.IDLE_EXAMPLE).any { it.equals(word, ignoreCase = true) }) {
                speech.speak(word ?: InlinePronunciation.IDLE_EXAMPLE, speechSpeed().multiplier)
            }
        }
    }

    /** Only an explicit learner action calls this; opening the panel never sends editor text. */
    fun requestLesson(english: String) { scope.launch { requestLessonChecked(english) } }
    private suspend fun requestLessonChecked(english: String) {
        val value = result.value
        val example = value.english.isBlank() && !value.pending && value.error.isBlank() &&
            english == InlinePronunciation.IDLE_EXAMPLE
        val owner = snapshot
        val ic = service.currentInputConnection ?: return
        val session = service.uiState.value.inputSessionId
        if (!enabled() || english.isBlank() || (!example &&
            (value.english != english || value.pending || value.error.isNotBlank() ||
                owner == null || capture()?.first != owner || connection !== ic))) return
        cancelLesson()
        val ticket = lessonGeneration
        val editorGeneration = generation
        lessonEnglish.value = english
        lesson.value = null
        lessonLoading.value = true
        suspend fun stillCurrent(): Boolean = ticket == lessonGeneration && editorGeneration == generation &&
            enabled() && service.currentInputConnection === ic && service.uiState.value.inputSessionId == session &&
            if (example) result.value.english.isBlank() && !result.value.pending && result.value.error.isBlank()
            else result.value.english == english && capture()?.first == owner
        lessonJob = scope.launch {
            try {
                val explanation = lessonClient.explain(english)
                if (stillCurrent()) lesson.value = explanation
            } catch (cancelled: CancellationException) {
                throw cancelled
            } catch (failure: LearningLessonClient.Failure) {
                if (stillCurrent()) lesson.value = LearningLesson.Lesson("", LearningLesson.Status.ERROR,
                    failure.message ?: "讲解暂不可用，请稍后重试")
            } catch (_: Exception) {
                if (stillCurrent()) lesson.value = LearningLesson.Lesson("", LearningLesson.Status.ERROR,
                    "讲解暂不可用，请稍后重试")
            } finally {
                if (ticket == lessonGeneration) lessonLoading.value = false
            }
        }
    }

    fun cancelLesson() {
        lessonGeneration++
        lessonJob?.cancel()
        lessonJob = null
        lessonLoading.value = false
    }

    private fun clearLesson() {
        cancelLesson()
        lesson.value = null
        lessonEnglish.value = ""
    }
    private fun toast(text: String) = Toast.makeText(service, text, Toast.LENGTH_SHORT).show()
    fun reset() { previousSession = null; previousConnection = null; originalText = null; refreshProbe?.cancel(); refreshGuard.clear(); clearLesson(); phonicsExpanded.value = false; generation++; job?.cancel(); result.value = LearningResult(); snapshot = null; connection = null; composingStart = -1; composingEnd = -1; cache.clear(); synchronized(parts) { parts.clear() }; speech.stop() }
    fun close() { reset(); scope.cancel(); speech.close() }
}
