package com.kingzcheung.xime.service

import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import com.kingzcheung.xime.keyboard.KeyboardPage
import com.kingzcheung.xime.keyboard.OverlayRoute
import com.kingzcheung.xime.settings.KeyboardHeightProfiles
import com.kingzcheung.xime.settings.SettingsPreferences
import com.kingzcheung.xime.ui.keyboard.ToolbarHeightDragSession
import kotlin.math.roundToInt

/** Library previews have their own height, so making a PDF taller does not enlarge typing keys. */
internal class ToolbarHeightAdjustment(private val service: XimeInputMethodService) {
    private var draft by mutableStateOf<Int?>(null)
    private var libraryDrag = false
    private var generation = 0

    fun cancel() {
        generation++
        draft = null
    }

    fun typingPreview(): Int? = draft.takeUnless { libraryDrag }

    fun libraryHeight(base: Int, available: Int): Int {
        val config = service.resources.configuration
        val landscape = config.screenWidthDp > config.screenHeightDp
        val stored = SettingsPreferences.getPrefsPublic(service).getInt(libraryKey(landscape), base)
        return (draft.takeIf { libraryDrag } ?: stored).coerceIn(libraryHeightBounds(available))
    }

    fun start(initialHeight: Int): ToolbarHeightDragSession? {
        val state = service.uiState.value
        if (!service.isInputViewShown || state.showKeyboardResize || state.isCompact || state.voiceCollapsed || state.handwritingExpanded) {
            android.util.Log.d("ToolbarHeightDrag", "start blocked visible=${service.isInputViewShown} resize=${state.showKeyboardResize} compact=${state.isCompact} voice=${state.voiceCollapsed} handwriting=${state.handwritingExpanded}")
            return null
        }
        if (state.isFloatingMode && SettingsPreferences.floatingGeometryLocked(service)) return null
        val page = service.keyboardViewModel.page.value
        libraryDrag = (page as? KeyboardPage.Overlay)?.route == OverlayRoute.Library
        val isLibrary = libraryDrag
        val landscape = service.resources.configuration.screenWidthDp > service.resources.configuration.screenHeightDp
        val screenHeight = service.resources.configuration.screenHeightDp
        val bounds = if (isLibrary) libraryHeightBounds(screenHeight - state.keyboardBottomPaddingDp - service.keyboardBottomSpaceDp(state))
            else if (state.isFloatingMode) com.kingzcheung.xime.ui.keyboard.floatingStoredHeightBounds(screenHeight, landscape)
            else KeyboardHeightProfiles.fixedBounds(service, landscape)
        val density = service.resources.displayMetrics.density
        val editor = service.currentInputEditorInfo?.let { ToolbarHeightEditor(it.packageName, it.fieldId, it.inputType) }
        val id = ++generation
        var value = initialHeight.coerceIn(bounds)
        draft = value
        android.util.Log.d("ToolbarHeightDrag", "start library=$isLibrary initial=$initialHeight bounds=$bounds")
        // Layout-affecting IME insets can make a host restart the same editor. Its temporary
        // inputSessionId changes, but that must not stop a geometry-only held gesture.
        // Different fields, hidden windows and real finish/cancel still invalidate it.
        fun current() = id == generation && service.isInputViewShown && sameToolbarHeightEditor(
            state.inputSessionId, service.uiState.value.inputSessionId, editor,
            service.currentInputEditorInfo?.let { ToolbarHeightEditor(it.packageName, it.fieldId, it.inputType) },
        ) && service.keyboardViewModel.page.value == page && service.uiState.value.isFloatingMode == state.isFloatingMode
        var reportedInvalid = false
        return ToolbarHeightDragSession(move = { rawDeltaY ->
            if (current()) {
                value = draggedToolbarHeight(initialHeight, rawDeltaY, density, bounds)
                draft = value
            } else if (!reportedInvalid) {
                reportedInvalid = true
                android.util.Log.d("ToolbarHeightDrag", "move invalidated sessionChanged=${service.uiState.value.inputSessionId != state.inputSessionId} pageChanged=${service.keyboardViewModel.page.value != page}")
            }
        }, finish = { commit ->
            if (id == generation) {
                android.util.Log.d("ToolbarHeightDrag", "finish commit=$commit current=${current()} library=$isLibrary height=$value")
                if (commit && current()) {
                    if (isLibrary) SettingsPreferences.getPrefsPublic(service).edit().putInt(libraryKey(landscape), value).apply()
                    else {
                        KeyboardHeightProfiles.save(service, state.isFloatingMode, landscape, value, screenHeight)
                        service.uiState.value = service.uiState.value.copy(keyboardHeightDp = value)
                    }
                }
                draft = null
                generation++
            }
        })
    }
}

internal data class ToolbarHeightEditor(val packageName: String?, val fieldId: Int, val inputType: Int)

internal fun sameToolbarHeightEditor(
    initialSession: Long, currentSession: Long, initial: ToolbarHeightEditor?, current: ToolbarHeightEditor?,
): Boolean = if (initialSession == currentSession) initial == current
    else initial != null && !initial.packageName.isNullOrEmpty() && initial == current

internal fun libraryKey(landscape: Boolean) = if (landscape) "library_preview_height_landscape_dp" else "library_preview_height_dp"
internal fun libraryHeightBounds(available: Int): IntRange {
    // Always leave some application content visible above the IME.
    val maximum = (available - 120).coerceAtLeast(1)
    return minOf(180, maximum)..maximum
}

internal fun draggedToolbarHeight(initial: Int, rawDeltaY: Float, density: Float, bounds: IntRange): Int =
    (initial - rawDeltaY / density.coerceAtLeast(.1f)).roundToInt().coerceIn(bounds)
