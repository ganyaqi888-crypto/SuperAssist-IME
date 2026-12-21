package com.kingzcheung.xime.service

import com.kingzcheung.xime.rime.RimeCandidate
import com.kingzcheung.xime.rime.RimeProcessResult
import kotlinx.coroutines.*
import org.junit.Assert.*
import org.junit.Test

class CandidateCommitTransactionTest {
    @Test fun unhandledKeyUsesOnlyTheStillMatchingNativeShortCodeRow() {
        val state = CandidateState(candidates = listOf("的", "都"), inputText = "d",
            isComposing = true, engineRevision = 2L,
            candidateActions = listOf(CandidateAction.engine(1), CandidateAction.engine(0)))
        val result = RimeProcessResult(false, "", "d", "d",
            arrayOf(RimeCandidate("都", ""), RimeCandidate("的", "")), false, false, false,
            engineRevision = 3L)
        fun index(view: CandidateState = state, current: RimeProcessResult = result) =
            view.shortCodeFallbackIndex("rime_ice", current)
        assertEquals(1, index())
        assertNull(index(state.copy(candidateActions = emptyList())))
        assertNull(index(state.copy(candidateActions = listOf(CandidateAction.plugin("的")))))
        assertNull(index(current = result.copy(inputText = "de")))
        assertNull(index(current = result.copy(candidates = result.candidates.reversedArray())))
        assertNull(index(current = result.copy(engineRevision = 0L)))
        assertNull(index(current = result.copy(hasPrevPage = true)))
        assertNull(state.shortCodeFallbackIndex("double_pinyin", result))
    }

    @Test fun shortCodeUsesOnlySingleKeysFromTheMatchingEngineAndOnlyOneHanCharacter() {
        fun capture(schema: String, input: String, digits: String = "", word: String = "的") =
            ShortCodePick.capture(schema, input, digits, word)
        assertEquals("d", capture("rime_ice", "d")?.code)
        assertEquals("3", capture("t9_pinyin", "3", "3")?.code)
        assertEquals("𠮷", capture("rime_ice", "j", word = "𠮷")?.word)
        for (input in listOf("", "D", "de", "3", "d'")) assertNull(capture("rime_ice", input))
        for (input in listOf("", "0", "1", "33", "d")) assertNull(capture("t9_pinyin", input, input))
        assertNull(capture("t9_pinyin", "3", "4"))
        assertNull(capture("t9_pinyin", "3"))
        assertNull(capture("rime_ice", "d", "3"))
        assertNull(capture("double_pinyin", "d"))
        for (word in listOf("", "好的", "a", "1", "😊", "。"))
            assertNull(capture("rime_ice", "d", word = word))
    }

    @Test fun shortCodeRequiresMatchingHostAcceptanceEvenOnRetry() = runBlocking {
        val pick = checkNotNull(ShortCodePick.capture("rime_ice", "d", "", "的"))
        assertFalse(pick.matches(TextCommitResult.ACCEPTED_INTERNAL, pick.word))
        assertFalse(pick.matches(TextCommitResult.ACCEPTED_HOST, "都"))
        assertFalse(pick.matches(TextCommitResult.ACCEPTED_HOST, "的。"))
        val owner = InputCommandOwner(1, 1) {}
        val selected = PendingCandidateCommit(owner, pick.word, false)
        val learned = mutableListOf<String>()
        withContext(owner.context()) {
            for (result in listOf(TextCommitResult.REJECTED, TextCommitResult.NO_CONNECTION, TextCommitResult.ACCEPTED_HOST)) {
                selected.deliver(
                    submit = { text ->
                        if (pick.matches(result, text)) learned.add(pick.code + pick.word)
                        result
                    },
                    rejected = { assertTrue(learned.isEmpty()) },
                    accepted = { assertEquals(listOf("d的"), learned) },
                )
            }
        }
        assertEquals(listOf("d的"), learned)
    }

    @Test fun rejectionRetainsTextAndRetryRunsAcceptedEffectsExactlyOnce() = runBlocking {
        val owner = InputCommandOwner(1, 1) {}
        val selected = PendingCandidateCommit(owner, "重复重复", true)
        var retained: PendingCandidateCommit? = null
        var submitted = 0
        var learned = 0
        var cleared = 0
        withContext(owner.context()) {
            for (result in listOf(TextCommitResult.REJECTED, TextCommitResult.NO_CONNECTION, TextCommitResult.ACCEPTED_HOST)) {
                selected.deliver(
                    submit = { assertEquals("重复重复", it); submitted++; result },
                    rejected = { retained = it },
                    accepted = { learned++; cleared++; retained = null },
                )
                if (!result.accepted) {
                    assertSame(selected, retained)
                    assertEquals(0, learned)
                    assertEquals(0, cleared)
                }
            }
        }
        assertNull(retained)
        assertEquals(3, submitted)
        assertEquals(1, learned)
        assertEquals(1, cleared)
    }

    @Test fun expiredRetryNeverDeliversToNewEditorAndMissingOwnerIsAnError(): Unit = runBlocking {
        var current = true
        val owner = InputCommandOwner(1, 1) { if (!current) throw CancellationException("editor changed") }
        val selected = PendingCandidateCommit(owner, "旧输入框文字", false)
        var deliveries = 0
        current = false
        try {
            withContext(owner.context()) {
                selected.deliver({ deliveries++; TextCommitResult.ACCEPTED_HOST }, {}, {})
            }
            fail("expired owner must cancel")
        } catch (_: CancellationException) { }
        assertEquals(0, deliveries)
        assertThrows(IllegalStateException::class.java) { InputCommandOwner.requireOwner() }
    }
}
