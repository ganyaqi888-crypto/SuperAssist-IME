package com.kingzcheung.xime.service

import org.junit.Assert.*
import org.junit.Test

class ToolbarHeightAdjustmentTest {
    @Test fun libraryLeavesApplicationVisibleAndHandlesSmallScreens() {
        assertEquals(180..680, libraryHeightBounds(800))
        assertEquals(180..280, libraryHeightBounds(400))
        assertEquals(120..120, libraryHeightBounds(240))
        assertEquals(1..1, libraryHeightBounds(0))
        for (available in listOf(160, 240, 400, 800, 1280)) {
            val bounds = libraryHeightBounds(available)
            assertTrue(bounds.first > 0 && bounds.first <= bounds.last)
            assertTrue(bounds.last + 120 <= available)
        }
    }

    @Test fun rawScreenDragDoesNotAccumulateMovingWindowOrigin() {
        val bounds = 180..680
        assertEquals(400, draggedToolbarHeight(300, -300f, 3f, bounds))
        // Identical finger position after relayout must keep the same height.
        assertEquals(400, draggedToolbarHeight(300, -300f, 3f, bounds))
        assertEquals(250, draggedToolbarHeight(300, 150f, 3f, bounds))
        assertEquals(680, draggedToolbarHeight(300, -3000f, 3f, bounds))
        assertEquals(180, draggedToolbarHeight(300, 3000f, 3f, bounds))
        assertEquals(300, draggedToolbarHeight(300, 0f, 3f, bounds))
    }

    @Test fun libraryHeightUsesDistinctOrientationPreferences() {
        assertNotEquals(libraryKey(false), libraryKey(true))
        assertFalse(libraryKey(false).startsWith("keyboard_height"))
    }

    @Test fun sameEditorRestartPreservesGeometryGestureButNewEditorDoesNot() {
        val editor = ToolbarHeightEditor("test.host", 10, 1)
        assertTrue(sameToolbarHeightEditor(1L, 2L, editor, editor.copy()))
        assertFalse(sameToolbarHeightEditor(1L, 2L, editor, editor.copy(fieldId = 11)))
        assertFalse(sameToolbarHeightEditor(1L, 2L, editor, editor.copy(packageName = "other.host")))
        assertFalse(sameToolbarHeightEditor(1L, 2L, editor, editor.copy(inputType = 2)))
        assertFalse(sameToolbarHeightEditor(1L, 2L, editor, null))
        assertFalse(sameToolbarHeightEditor(1L, 2L, null, null))
        assertFalse(sameToolbarHeightEditor(1L, 2L, editor.copy(packageName = null), editor.copy(packageName = null)))
        assertTrue(sameToolbarHeightEditor(1L, 1L, editor, editor))
    }
}
