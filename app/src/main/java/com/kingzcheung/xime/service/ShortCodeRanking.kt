package com.kingzcheung.xime.service

import com.kingzcheung.xime.learning.ShortCodeMemory
import com.kingzcheung.xime.settings.IncognitoState
import com.kingzcheung.xime.settings.SettingsPreferences

/** Null is only the preflight where the original engine key is still unknown. */
internal fun learningAllowed(code: String?, single: Boolean, phrases: Boolean) = when {
    code == null -> single || phrases
    code.length > 1 -> phrases
    else -> single
}

/** Only move existing native rows. Keep every non-engine slot and the global page untouched.
 * Swapping just two rows avoids disturbing any intervening pins, including custom positions.
 */
internal fun CandidateState.promoteShortCode(
    word: String, pinned: (String) -> Boolean?
): CandidateState {
    if (hasPrevPage || !isComposing || isShowingRecentClipboard || showsCalculator ||
        candidates.size < 2 || candidates.first() == word || engineRevision == 0L ||
        candidateComments.size != candidates.size ||
        candidateActions.isNotEmpty() && candidateActions.size != candidates.size) return this
    val target = candidates.indexOf(word)
    if (target <= 0 || candidates.lastIndexOf(word) != target) return this
    val actions = candidateActions.ifEmpty { candidates.indices.map(CandidateAction::engine) }
    if (actions[0].isPluginCandidate || actions[target].isPluginCandidate ||
        actions[0].isPrivate || actions[target].isPrivate ||
        actions[0].glideInput != null || actions[target].glideInput != null ||
        actions[0].engineIndex == actions[target].engineIndex) return this
    if (pinned(candidates.first()) != false || pinned(word) != false) return this
    fun <T> List<T>.swap(): List<T> = toMutableList().also { java.util.Collections.swap(it, 0, target) }
    return copy(candidates = candidates.swap(), candidateComments = candidateComments.swap(),
        candidateActions = actions.swap())
}

internal fun CandidateState.withShortCodePreference(
    service: XimeInputMethodService, raw: String, ascii: Boolean
): CandidateState {
    if (ascii || raw.length !in 1..24 || hasPrevPage || !isComposing || candidates.size < 2 ||
        (raw.length>1 && !ShortCodeMemory.phrasesEnabled()) ||
        service.t9PartialSegments.isNotEmpty() || service.isSecretEditor() || IncognitoState.active) return this
    val ui = service.uiState.value
    if (ui.inputTarget.isInternal || ui.isVoiceMode) return this
    when (ui.currentSchemaId) {
        "rime_ice" -> if (raw.any { it !in 'a'..'z' }) return this
        "t9_pinyin" -> if (raw.any { it !in '2'..'9' }) return this
        else -> return this
    }
    val word = ShortCodeMemory.preferred(raw) ?: return this
    if (!learningAllowed(raw, SettingsPreferences.shortCodeEnabled(service),
            ShortCodeMemory.phrasesEnabled()) || SettingsPreferences.isLockWordOrder(service) ||
        SettingsPreferences.isIncognito(service) ||
        !service.rimeEngine.isCandidateRevisionCurrent(engineRevision)) return this
    return promoteShortCode(word, service.rimeEngine::candidatePinState)
}

/** Preserve an already visible choice on a background refinement only. Never reuse old indices. */
internal fun CandidateState.keepVisibleFirst(
    old: CandidateState, refined: Long?, pinned: (String) -> Boolean?
): CandidateState {
    if (refined != engineRevision || !old.isComposing || old.hasPrevPage || old.showsCalculator ||
        old.isShowingRecentClipboard || old.candidates.isEmpty()) return this
    val action = old.candidateActions.firstOrNull()
    if (action != null && (action.isPluginCandidate || action.isPrivate || action.glideInput != null)) return this
    return promoteShortCode(old.candidates.first(), pinned)
}
