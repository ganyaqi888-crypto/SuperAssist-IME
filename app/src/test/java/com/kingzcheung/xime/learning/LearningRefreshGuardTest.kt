package com.kingzcheung.xime.learning

import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.async
import kotlinx.coroutines.yield
import kotlinx.coroutines.test.runTest
import org.junit.Assert.*
import org.junit.Test

class LearningRefreshGuardTest {
    private val text = LearningText("今天天气很好", 6, 6, 6, 6, "", "", 1)

    @Test fun repeatedSelectionAndCandidateNotificationsKeepTheSameOwner() {
        val guard = LearningRefreshGuard()
        val connection = Any()
        assertTrue(guard.shouldRefresh(true, text, connection))
        // A new Kotlin object with identical editor data is still the same source.
        repeat(50) { assertFalse(guard.shouldRefresh(true, text.copy(), connection)) }
    }

    @Test fun emptyAndEnglishEditorsKeepStableRefreshOwners() {
        listOf("", "Hello", "🙂123").forEach { raw ->
            val guard = LearningRefreshGuard()
            val connection = Any()
            val owner = LearningText(raw, raw.length, raw.length, raw.length, raw.length, "", "", 1)
            if (raw == "Hello") assertEquals(raw, owner.source()) else assertNull(owner.source())
            assertTrue(guard.shouldRefresh(true, owner, connection))
            assertFalse(guard.shouldRefresh(true, owner.copy(), connection))
        }
    }

    @Test fun everyRelevantEditorFieldInvalidatesThePriorOwner() {
        val changes = listOf(text.copy(raw = "明天天气很好"), text.copy(selectionStart = 0),
            text.copy(selectionEnd = 0), text.copy(composingStart = 0), text.copy(composingEnd = 0),
            text.copy(candidate = "晴天"), text.copy(code = "qingtian"), text.copy(session = 2))
        changes.forEach { changed ->
            val guard = LearningRefreshGuard()
            val connection = Any()
            guard.shouldRefresh(true, text, connection)
            assertTrue(changed.toString(), guard.shouldRefresh(true, changed, connection))
        }
    }

    @Test fun equalButDistinctInputConnectionsStillInvalidate() {
        class Connection { override fun equals(other: Any?) = other is Connection; override fun hashCode() = 1 }
        val first = Connection()
        val second = Connection()
        assertEquals(first, second)
        val guard = LearningRefreshGuard()
        guard.shouldRefresh(true, text, first)
        assertTrue(guard.shouldRefresh(true, text, second))
        assertFalse(guard.shouldRefresh(true, text, second))
    }

    @Test fun unavailableCaptureIsNeverMistakenForAnUnchangedEmptyEditor() {
        val guard = LearningRefreshGuard()
        val connection = Any()
        guard.shouldRefresh(true, text, connection)
        repeat(2) { assertTrue(guard.shouldRefresh(true, null, connection)) }
        assertTrue(guard.shouldRefresh(true, text, connection))
        repeat(2) { assertTrue(guard.shouldRefresh(true, text, null)) }
        assertTrue(guard.shouldRefresh(true, text, connection))
    }

    @Test fun disablingAndReenablingCannotReuseStaleEnabledState() {
        val guard = LearningRefreshGuard()
        val connection = Any()
        guard.shouldRefresh(true, text, connection)
        assertTrue(guard.shouldRefresh(false, null, null))
        assertTrue(guard.shouldRefresh(true, text, connection))
        assertFalse(guard.shouldRefresh(true, text, connection))
    }

    @Test fun explicitRetryRunsOnceWithoutTurningDuplicateCallbacksIntoRetries() {
        val guard = LearningRefreshGuard()
        val connection = Any()
        guard.shouldRefresh(true, text, connection)
        assertFalse(guard.shouldRefresh(true, text, connection))
        assertTrue(guard.shouldRefresh(true, text, connection, force = true))
        assertFalse(guard.shouldRefresh(true, text, connection))
    }

    @Test fun resetInvalidatesEvenTheSameEditorAndConnection() {
        val guard = LearningRefreshGuard()
        val connection = Any()
        guard.shouldRefresh(true, text, connection)
        guard.clear()
        assertTrue(guard.shouldRefresh(true, text, connection))
    }

    @Test fun duplicateNotificationDoesNotCancelDelayedLessonButRealEditDoes() = runTest {
        val guard = LearningRefreshGuard()
        val connection = Any()
        guard.shouldRefresh(true, text, connection)
        val response = CompletableDeferred<String>()
        val request = async { response.await() }
        yield() // The request is genuinely suspended waiting for its response before the callback.
        if (guard.shouldRefresh(true, text.copy(), connection)) request.cancel()
        assertFalse(request.isCancelled)
        response.complete("在线独有讲解")
        assertEquals("在线独有讲解", request.await())

        val secondResponse = CompletableDeferred<String>()
        val secondRequest = async { secondResponse.await() }
        yield()
        if (guard.shouldRefresh(true, text.copy(raw = "明天天气很好"), connection)) secondRequest.cancel()
        assertTrue(secondRequest.isCancelled)
    }
}
