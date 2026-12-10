package com.kingzcheung.xime.ui.keyboard

import org.junit.Assert.*
import org.junit.Test

class ToolbarHeightPointerCaptureTest {
    private val move = ToolbarHeightPointerCapture.Action.MOVE
    private val up = ToolbarHeightPointerCapture.Action.UP
    private val cancel = ToolbarHeightPointerCapture.Action.CANCEL

    @Test fun noCaptureCannotResizeOtherControls() {
        val capture = ToolbarHeightPointerCapture()
        assertFalse(capture.dispatch(move, 10, 0, 1, 100f))
        assertFalse(capture.dispatch(up, 10, 0, 1, 100f))
    }

    @Test fun nativeStreamSurvivesLocalRelayoutAndCommitsOnlyOnItsUp() {
        val capture = ToolbarHeightPointerCapture()
        val deltas = mutableListOf<Float>()
        val finishes = mutableListOf<Boolean>()
        val token = capture.begin(10, 7, 800f, deltas::add, finishes::add)
        assertTrue(capture.dispatch(move, 10, 7, 1, 700f))
        // The Compose node may cancel its local stream after relayout. It checks owns(token)
        // and leaves the native stream alone rather than dispatching a synthetic native cancel.
        assertTrue(capture.owns(token))
        assertTrue(finishes.isEmpty())
        assertTrue(capture.dispatch(move, 10, 7, 1, 500f))
        assertTrue(capture.dispatch(up, 10, 7, 1, 480f))
        assertEquals(listOf(-100f, -300f, -320f), deltas)
        assertEquals(listOf(true), finishes)
        assertFalse(capture.isActive)
        assertFalse(capture.dispatch(up, 10, 7, 1, 480f))
    }

    @Test fun realCancelRollsBackAndDoesNotMoveOrCommitOnLaterUp() {
        val capture = ToolbarHeightPointerCapture()
        val deltas = mutableListOf<Float>()
        val finishes = mutableListOf<Boolean>()
        capture.begin(10, 0, 800f, deltas::add, finishes::add)
        capture.dispatch(move, 10, 0, 1, 700f)
        capture.dispatch(cancel, 10, 0, 1, 600f)
        capture.dispatch(up, 10, 0, 1, 600f)
        assertEquals(listOf(-100f), deltas)
        assertEquals(listOf(false), finishes)
    }

    @Test fun differentStreamPointerOrMultitouchRollsBack() {
        for (event in listOf(Triple(11L, 0, 1), Triple(10L, 1, 1), Triple(10L, 0, 2))) {
            val capture = ToolbarHeightPointerCapture()
            val finishes = mutableListOf<Boolean>()
            capture.begin(10, 0, 800f, { fail("Invalid pointer moved height") }, finishes::add)
            capture.dispatch(move, event.first, event.second, event.third, 700f)
            assertEquals(listOf(false), finishes)
            assertFalse(capture.isActive)
        }
    }

    @Test fun disposalCancelsOnceAndStaleOwnerCannotCancelNewCapture() {
        val capture = ToolbarHeightPointerCapture()
        val finishes = mutableListOf<Boolean>()
        val old = capture.begin(10, 0, 800f, {}, finishes::add)
        val next = capture.begin(20, 0, 800f, {}, finishes::add)
        assertEquals(listOf(false), finishes)
        capture.cancel(old)
        assertTrue(capture.owns(next))
        capture.cancel(next)
        capture.cancel(next)
        assertEquals(listOf(false, false), finishes)
        assertFalse(capture.isActive)
    }
}
