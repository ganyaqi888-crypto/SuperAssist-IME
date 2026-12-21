package com.kingzcheung.xime.service

import org.junit.Assert.*
import org.junit.Test

class ShortCodeRankingTest {
    private val menu = CandidateState(
        inputText = "d", isComposing = true, engineRevision = 19L,
        candidates = listOf("都", "多", "的"),
        candidateComments = listOf("dou", "duo", "de")
    )

    @Test fun pausePreservesDisplayedWordAndSelectsNewEngineRow() {
        val revised = menu.copy(engineRevision=20L, candidates=listOf("的","多","都"),
            candidateComments=listOf("de","duo","dou"))
        repeat(10000) {
            val result = revised.keepVisibleFirst(menu,20L) { false }
            assertEquals("都",result.candidates.first())
            assertEquals("dou",result.candidateComments.first())
            assertEquals(2,result.candidateActions.first().engineIndex)
            assertSame(revised,revised.keepVisibleFirst(menu,null){ false })
            assertSame(revised,revised.keepVisibleFirst(menu,20L){ true })
        }
    }

    @Test fun singleAndPhraseSwitchesAreIndependent() {
        for (single in listOf(true,false)) for (phrases in listOf(true,false)) {
            assertEquals(single || phrases,learningAllowed(null,single,phrases))
            for (k in listOf("d","3","")) assertEquals(single,learningAllowed(k,single,phrases))
            for (k in listOf("jishu","54748")) assertEquals(phrases,learningAllowed(k,single,phrases))
        }
    }
    @Test fun sourceIndexAndPronunciationTravelWithEachWord() {
        val changed = menu.promoteShortCode("的") { false }
        assertEquals(listOf("的", "多", "都"), changed.candidates)
        assertEquals(listOf("de", "duo", "dou"), changed.candidateComments)
        assertEquals(listOf(2, 1, 0), changed.candidateActions.map { it.engineIndex })
        assertEquals(CandidateForgetTarget(2, "的"), changed.forgetTarget(0, false))
        assertEquals(CandidateForgetTarget(0, "都"), changed.forgetTarget(2, false))
        assertEquals("都", menu.candidates.first())
    }

    @Test fun sharedPhraseSelectionKeepsTheOriginalEngineTarget() {
        val file=java.io.File("src/learning/assets/habits/phrase-v1.tsv")
        val book=com.kingzcheung.xime.learning.PhraseBook(file.readBytes())
        val ballot=com.kingzcheung.xime.learning.PhraseBallot(book)
        ballot.apply(listOf(listOf(1723)),1000L)
        for (key in listOf("jishu","54748")) {
            val original=menu.copy(inputText=key,candidates=listOf("技术","基数","计数"),
                candidateComments=listOf("first","second","third"))
            val winner=checkNotNull(ballot.preferred(key,1000L))
            val promoted=original.promoteShortCode(winner) { false }
            assertEquals("计数",promoted.candidates.first())
            assertEquals(2,promoted.candidateActions.first().engineIndex)
            assertEquals("third",promoted.candidateComments.first())
            assertEquals(CandidateForgetTarget(2,"计数"),promoted.forgetTarget(0,false))
            assertSame(original,original.promoteShortCode(winner) { it=="技术" })
            assertSame(original,original.promoteShortCode(winner) { it=="计数" })
            assertNull(ballot.edit(key,winner,false,1000L))
        }
    }

    @Test fun noInjectionOnMissingDuplicateOrOtherPage() {
        for (state in listOf(menu.copy(hasPrevPage = true), menu.copy(engineRevision = 0),
            menu.copy(isComposing = false), menu.copy(candidateComments = emptyList()),
            menu.copy(candidates = listOf("都", "的", "的")), menu.copy(isShowingRecentClipboard = true))) {
            assertSame(state, state.promoteShortCode("的") { false })
        }
        assertSame(menu, menu.promoteShortCode("底") { false })
    }

    @Test fun manualPinAndBusyEngineAlwaysWin() {
        for (pinned in listOf("都", "的")) assertSame(menu, menu.promoteShortCode("的") { it == pinned })
        assertSame(menu, menu.promoteShortCode("的") { null })
    }

    @Test fun originalPluginMappingAndPrivateRowsSurvive() {
        val withContact = menu.copy(candidateActions = listOf(CandidateAction.engine(4),
            CandidateAction.contact("多"), CandidateAction.engine(1)))
        val changed = withContact.promoteShortCode("的") { false }
        assertEquals(listOf(1,-1,4), changed.candidateActions.map { it.engineIndex })
        assertTrue(changed.candidateActions[1].isPrivate)
        assertSame(withContact, withContact.promoteShortCode("多") { false })
        val withPlugin = menu.copy(candidateActions = listOf(CandidateAction.plugin("都"),
            CandidateAction.engine(0), CandidateAction.engine(1)))
        assertSame(withPlugin, withPlugin.promoteShortCode("的") { false })
    }
}
