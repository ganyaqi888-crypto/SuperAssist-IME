package com.kingzcheung.xime.ui.keyboard

/**
 * Owns an already-authorized Edit-button hold at the Android view boundary.
 * Local Compose cancellation during a resize cannot end this native pointer stream;
 * only its real UP commits, while cancellation, a new stream or multiple fingers roll back.
 */
internal class ToolbarHeightPointerCapture {
    enum class Action { MOVE, UP, CANCEL, OTHER }

    private class Active(
        val token: Any,
        val downTime: Long,
        val pointerId: Int,
        val downY: Float,
        val move: (Float) -> Unit,
        val finish: (Boolean) -> Unit,
    )

    private var active: Active? = null
    val isActive: Boolean get() = active != null

    fun owns(token: Any?): Boolean = token != null && active?.token === token

    fun begin(downTime: Long, pointerId: Int, downY: Float,
              move: (Float) -> Unit, finish: (Boolean) -> Unit): Any {
        cancel()
        return Any().also { active = Active(it, downTime, pointerId, downY, move, finish) }
    }

    fun cancel(token: Any? = null) {
        val owner = active ?: return
        if (token != null && owner.token !== token) return
        end(owner, false)
    }

    fun dispatch(action: Action, downTime: Long, pointerId: Int, pointerCount: Int, rawY: Float): Boolean {
        val owner = active ?: return false
        if (action == Action.CANCEL || owner.downTime != downTime || owner.pointerId != pointerId || pointerCount != 1) {
            end(owner, false)
        } else when (action) {
            Action.MOVE -> owner.move(rawY - owner.downY)
            Action.UP -> {
                owner.move(rawY - owner.downY)
                end(owner, true)
            }
            else -> end(owner, false)
        }
        return true
    }

    private fun end(owner: Active, commit: Boolean) {
        if (active !== owner) return
        // Clear ownership first: cleanup/recomposition must not finish the same gesture twice.
        active = null
        owner.finish(commit)
    }
}
