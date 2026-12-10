package com.kingzcheung.xime.learning

import android.speech.tts.TextToSpeech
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
import java.util.Locale

data class LearningResult(val source: String = "", val english: String = "", val pending: Boolean = false, val error: String = "")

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
    private var generation = 0L
    private val refreshGuard = LearningRefreshGuard()
    private var snapshot: LearningText? = null
    private var connection: InputConnection? = null
    private var composingStart = -1
    private var composingEnd = -1
    private val speech = NeuralEnglishSpeaker(service) { toast(it) }
    private val cache = object : LinkedHashMap<String, String>(32, .75f, true) {
        override fun removeEldestEntry(eldest: MutableMap.MutableEntry<String, String>?) = size > 64
    }
    private fun enabled() = SettingsPreferences.getPrefsPublic(service).getBoolean("english_learning_enabled", false) &&
        !IncognitoState.active && !service.isSecretEditor() && service.isInputViewShown &&
        !service.uiState.value.isAsciiMode && service.uiState.value.toolPanelPluginId.isEmpty()

    fun selectionChanged(start: Int, end: Int) { composingStart = start; composingEnd = end; refresh() }

    private fun capture(requireSource: Boolean = true): Pair<LearningText, InputConnection>? {
        if (!enabled()) return null
        val ic = service.currentInputConnection ?: return null
        val e = runCatching { ic.getExtractedText(ExtractedTextRequest().apply {
            hintMaxChars = 1024; hintMaxLines = 20; flags = InputConnection.GET_TEXT_WITH_STYLES
        }, 0) }.getOrNull() ?: return null
        if (e.startOffset != 0 || e.partialStartOffset >= 0 || e.text == null || e.text.length > 512 ||
            e.selectionStart !in 0..e.text.length || e.selectionEnd !in 0..e.text.length) return null
        val cs = service.candidateState.value
        val first = if (cs.isComposing && !cs.showsCalculator) cs.candidates.firstOrNull().orEmpty() else ""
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
        val active = enabled()
        val observed = if (active) capture(requireSource = false) else null
        if (!refreshGuard.shouldRefresh(active, observed?.first, observed?.second, force)) return
        clearLesson()
        generation++
        val epoch = generation
        job?.cancel(); speech.stop()
        snapshot = null; connection = null; result.value = LearningResult()
        if (!active) return
        job = scope.launch {
            delay(550)
            val (owner, ic) = capture() ?: return@launch
            val source = owner.source() ?: return@launch
            snapshot = owner; connection = ic
            cache[source]?.let { result.value = LearningResult(source, it); return@launch }
            result.value = LearningResult(source, pending = true)
            try {
                val english = withTimeout(20_000) { suspendCancellableCoroutine<String> { continuation ->
                    val id = OfflineTranslation.translate(service, source, "zh", "en", object : OfflineTranslateListener {
                        override fun onDone(text: String) { if (continuation.isActive) continuation.resumeWith(Result.success(text.trim())) }
                        override fun onError(message: String) { if (continuation.isActive) continuation.resumeWith(Result.failure(IllegalStateException(message))) }
                    }, channel = "english-learning")
                    continuation.invokeOnCancellation { OfflineTranslation.cancel(id) }
                } }
                if (epoch != generation || capture()?.first != owner || service.currentInputConnection !== ic) return@launch
                check(english.isNotBlank()) { "本地翻译没有结果" }
                cache[source] = english
                result.value = LearningResult(source, english)
            } catch (e: TimeoutCancellationException) {
                if (epoch == generation) result.value = LearningResult(source, error = "本地翻译超时，继续打字可重试")
            } catch (e: CancellationException) { throw e
            } catch (e: Exception) {
                if (epoch == generation) result.value = LearningResult(source, error = e.message ?: "本地翻译暂不可用")
            }
        }
    }

    /** Explicit double tap on English: revalidate immediately, replace exactly this editor. */
    fun replace(send: Boolean = false) {
        val owner = snapshot ?: return
        val ic = connection ?: return
        val english = result.value.english.takeIf { it.isNotBlank() } ?: return
        if (!enabled() || capture()?.first != owner || service.currentInputConnection !== ic) { refresh(); return }
        service.keyRouter.postRimeJob("learning-replace") {
            val accepted = withContext(Dispatchers.Main) {
                if (!enabled() || capture()?.first != owner || service.currentInputConnection !== ic) false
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
                        if (send) {
                            val editor = service.currentInputEditorInfo
                            val canSend = editor != null &&
                                (editor.imeOptions and android.view.inputmethod.EditorInfo.IME_MASK_ACTION) == android.view.inputmethod.EditorInfo.IME_ACTION_SEND
                            if (!canSend || !ic.performEditorAction(android.view.inputmethod.EditorInfo.IME_ACTION_SEND)) {
                                toast("英文已填入，请点击应用的发送按钮")
                            }
                        }
                    }
                }
            }
        }
    }

    fun speak(word: String? = null) {
        if (snapshot == null || capture()?.first != snapshot) return
        val text = word ?: result.value.english
        if (text.isNotBlank()) speech.speak(text)
    }
    /** Idle demo is listen-only: it never supplies a replacement snapshot. */
    fun speakExample(word: String? = null) {
        val value = result.value
        if (enabled() && value.english.isEmpty() && !value.pending && value.error.isEmpty()) {
            if (word == null || Phonics.words(InlinePronunciation.IDLE_EXAMPLE).any { it.equals(word, ignoreCase = true) }) {
                speech.speak(word ?: InlinePronunciation.IDLE_EXAMPLE)
            }
        }
    }

    /** Only an explicit learner action calls this; opening the panel never sends editor text. */
    fun requestLesson(english: String) {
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
        fun stillCurrent(): Boolean = ticket == lessonGeneration && editorGeneration == generation &&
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
    fun reset() { refreshGuard.clear(); clearLesson(); phonicsExpanded.value = false; generation++; job?.cancel(); result.value = LearningResult(); snapshot = null; connection = null; composingStart = -1; composingEnd = -1; cache.clear(); speech.stop() }
    fun close() { reset(); scope.cancel(); speech.close() }
}
