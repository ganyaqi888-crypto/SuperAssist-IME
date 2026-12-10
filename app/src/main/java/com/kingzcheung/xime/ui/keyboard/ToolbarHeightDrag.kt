package com.kingzcheung.xime.ui.keyboard

import android.os.Handler
import android.os.Looper
import android.view.MotionEvent
import android.view.ViewConfiguration
import androidx.compose.foundation.interaction.MutableInteractionSource
import androidx.compose.foundation.interaction.PressInteraction
import androidx.compose.runtime.*
import androidx.compose.ui.ExperimentalComposeUiApi
import androidx.compose.ui.Modifier
import androidx.compose.ui.composed
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.hapticfeedback.HapticFeedbackType
import androidx.compose.ui.input.pointer.pointerInteropFilter
import androidx.compose.ui.input.pointer.RequestDisallowInterceptTouchEvent
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalHapticFeedback
import androidx.compose.ui.platform.LocalView
import androidx.compose.ui.semantics.onClick
import androidx.compose.ui.semantics.semantics
import kotlin.math.hypot

/** One held pointer owns the adjustment; cancellation restores the prior height. */
class ToolbarHeightDragSession(val move: (Float) -> Unit, val finish: (Boolean) -> Unit)

internal data class ToolbarHeightDragTarget(
    val heightDp: Int,
    val start: (Int) -> ToolbarHeightDragSession?,
)
internal val LocalToolbarHeightDragTarget = staticCompositionLocalOf<ToolbarHeightDragTarget?> { null }

/** Raw screen coordinates stay stable when changing the IME window's top edge. */
@OptIn(ExperimentalComposeUiApi::class)
internal fun Modifier.toolbarHeightDrag(
    target: ToolbarHeightDragTarget,
    source: MutableInteractionSource,
    onClick: () -> Unit,
): Modifier = composed {
    val latestTarget by rememberUpdatedState(target)
    val latestClick by rememberUpdatedState(onClick)
    val config = ViewConfiguration.get(LocalContext.current)
    val haptic = LocalHapticFeedback.current
    val handler = remember { Handler(Looper.getMainLooper()) }
    val view = LocalView.current
    val nativeCapture = remember(view) {
        generateSequence(view.parent) { it.parent }
            .filterIsInstance<com.kingzcheung.xime.service.VoiceKeyboardContainer>()
            .firstOrNull()?.toolbarHeightPointerCapture
    }
    val disallowIntercept = remember { RequestDisallowInterceptTouchEvent() }
    var downX by remember { mutableFloatStateOf(0f) }
    var downY by remember { mutableFloatStateOf(0f) }
    var downTime by remember { mutableLongStateOf(0L) }
    var pointerId by remember { mutableIntStateOf(0) }
    var captureToken by remember { mutableStateOf<Any?>(null) }
    var pending by remember { mutableStateOf<Runnable?>(null) }
    var pressed by remember { mutableStateOf<PressInteraction.Press?>(null) }
    var session by remember { mutableStateOf<ToolbarHeightDragSession?>(null) }
    var tap by remember { mutableStateOf(false) }
    var moved by remember { mutableStateOf(false) }
    fun releaseVisuals(commit: Boolean) {
        pending?.let(handler::removeCallbacks); pending = null
        disallowIntercept(false)
        pressed?.let { source.tryEmit(if (commit) PressInteraction.Release(it) else PressInteraction.Cancel(it)) }
        pressed = null
    }
    fun stop(commit: Boolean) {
        if (nativeCapture?.owns(captureToken) == true) {
            // A local caller may only cancel. The real Android UP owns committing.
            nativeCapture.cancel(captureToken)
        } else {
            session?.finish?.invoke(commit); session = null
            captureToken = null
            releaseVisuals(commit)
        }
    }
    DisposableEffect(Unit) { onDispose { stop(false) } }
    semantics { onClick("编辑文字") { latestClick(); true } }
        .pointerInteropFilter(requestDisallowInterceptTouchEvent = disallowIntercept) { event ->
            when (event.actionMasked) {
                MotionEvent.ACTION_DOWN -> {
                    stop(false)
                    downX = event.rawX; downY = event.rawY; tap = true; moved = false
                    downTime = event.downTime; pointerId = event.getPointerId(0)
                    android.util.Log.d("ToolbarHeightDrag", "down")
                    pressed = PressInteraction.Press(Offset(event.x, event.y)).also { source.tryEmit(it) }
                    pending = Runnable {
                        if (tap) {
                            tap = false
                            session = latestTarget.start(latestTarget.heightDp)
                            android.util.Log.d("ToolbarHeightDrag", "hold active=${session != null}")
                            if (session != null) {
                                // Once held, this gesture owns MOVE before the scrollable toolbar's
                                // Main pass. Otherwise horizontal finger drift can send us CANCEL.
                                disallowIntercept(true)
                                val owner = session!!
                                if (nativeCapture != null) {
                                    captureToken = nativeCapture.begin(downTime, pointerId, downY,
                                        move = { delta ->
                                            if (!moved) android.util.Log.d("ToolbarHeightDrag", "native first move")
                                            moved = true
                                            owner.move(delta)
                                        }, finish = { commit ->
                                            session = null
                                            captureToken = null
                                            owner.finish(commit)
                                            releaseVisuals(commit)
                                        })
                                    android.util.Log.d("ToolbarHeightDrag", "native capture")
                                }
                                haptic.performHapticFeedback(HapticFeedbackType.LongPress)
                            }
                        }
                    }.also { handler.postDelayed(it, ViewConfiguration.getLongPressTimeout().toLong()) }
                    true
                }
                MotionEvent.ACTION_MOVE -> {
                    if (event.pointerCount != 1) { tap = false; stop(false) }
                    else if (session != null) {
                        if (!moved) android.util.Log.d("ToolbarHeightDrag", "first move")
                        moved = true
                        session?.move?.invoke(event.rawY - downY)
                    }
                    else if (hypot(event.rawX - downX, event.rawY - downY) > config.scaledTouchSlop) {
                        tap = false; pending?.let(handler::removeCallbacks); pending = null
                    }
                    true
                }
                MotionEvent.ACTION_UP -> { val click = tap; tap = false; android.util.Log.d("ToolbarHeightDrag", "up moved=$moved click=$click"); stop(true); if (click) latestClick(); true }
                MotionEvent.ACTION_CANCEL -> {
                    tap = false
                    if (nativeCapture?.owns(captureToken) == true) {
                        android.util.Log.d("ToolbarHeightDrag", "local cancel while native capture owns stream")
                    } else {
                        android.util.Log.d("ToolbarHeightDrag", "cancel action=${event.actionMasked} moved=$moved")
                        stop(false)
                    }
                    true
                }
                MotionEvent.ACTION_POINTER_DOWN -> { tap = false; stop(false); true }
                else -> true
            }
        }
}
