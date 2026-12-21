package com.kingzcheung.xime.remote

import android.accessibilityservice.AccessibilityService
import android.accessibilityservice.GestureDescription
import android.graphics.Path
import android.view.accessibility.AccessibilityEvent
import android.view.accessibility.AccessibilityNodeInfo
import java.nio.ByteBuffer

/** Enabled explicitly in Android settings. Commands are accepted only by a live assist session. */
class AssistControl : AccessibilityService() {
    override fun dump(fd: java.io.FileDescriptor, writer: java.io.PrintWriter, args: Array<out String>) {
        if (args.contentEquals(arrayOf("habit-status"))) {
            writer.println(com.kingzcheung.xime.learning.HabitCloud.diagnostics())
            return
        }
        super.dump(fd, writer, args)
    }

    override fun onServiceConnected() {
        super.onServiceConnected()
        current = this
    }

    override fun onAccessibilityEvent(event: AccessibilityEvent?) {
        if (event?.isPassword == true) AssistHostService.stopActive()
    }

    override fun onInterrupt() = AssistHostService.stopActive()

    override fun onDestroy() {
        if (current === this) {
            current = null
            AssistHostService.stopActive()
        }
        super.onDestroy()
    }

    internal fun foregroundWindow(): Window? {
        val window = rootInActiveWindow ?: return null
        val focus = window.findFocus(AccessibilityNodeInfo.FOCUS_INPUT)
        val name = window.packageName?.toString()
        if (window.isPassword || focus?.isPassword == true || name == null || name == packageName ||
            name == "android" || name == "com.android.systemui" || name == "com.android.settings" ||
            name.endsWith(".permissioncontroller") || name.endsWith(".packageinstaller")
        ) return null
        return Window(name, window.windowId)
    }

    internal fun touch(command: ByteArray, width: Int, height: Int): Boolean {
        if (command.size != 20) return false
        val values = ByteBuffer.wrap(command)
        val coordinates = FloatArray(4) { values.float }
        val duration = values.int.toLong()
        if (coordinates.any { it !in 0f..1f } || duration !in 1..800) return false
        val path = Path().apply {
            moveTo(coordinates[0] * (width - 1), coordinates[1] * (height - 1))
            lineTo(coordinates[2] * (width - 1), coordinates[3] * (height - 1))
        }
        return dispatchGesture(
            GestureDescription.Builder().addStroke(GestureDescription.StrokeDescription(path, 0, duration)).build(),
            null,
            null,
        )
    }

    internal data class Window(val packageName: String, val id: Int)

    companion object {
        internal var current: AssistControl? = null
            private set
    }
}

/** Installed by the active SuperAssist input method. Called only on its main thread. */
internal object AssistEditor {
    var editor: ((String) -> Long?)? = null
    var commit: ((String, Long, String) -> Boolean)? = null
}
