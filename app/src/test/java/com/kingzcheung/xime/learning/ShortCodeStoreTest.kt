package com.kingzcheung.xime.learning

import android.app.Application
import androidx.test.core.app.ApplicationProvider
import java.io.File
import java.util.concurrent.Executor
import com.kingzcheung.xime.rime.RejectedCommit
import com.kingzcheung.xime.service.CandidateState
import com.kingzcheung.xime.service.ShortCodePick
import com.kingzcheung.xime.service.TextCommitResult
import com.kingzcheung.xime.service.promoteShortCode
import org.junit.Assert.*
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config

@RunWith(RobolectricTestRunner::class)
@Config(sdk = [34], application = Application::class)
class ShortCodeStoreTest {
    private val app get() = ApplicationProvider.getApplicationContext<Application>()
    private val disk get() = File(app.noBackupFilesDir, "sample.json")
    private val direct = Executor { it.run() }
    private fun open() = ShortCodeStore({ disk }, direct)

    @Test fun rejectedEditorAndImmediateDeletionDoNotPromoteOrEraseThePreviousChoice() {
        val live = open()
        val tracker = RejectedCommit()
        val pick = checkNotNull(ShortCodePick.capture("rime_ice", "d", "", "的"))
        repeat(3) { live.change(pick.code, pick.word, false) }
        tracker.committed("的", learned = true)
        tracker.learnShortCode("的") { live.recordWithUndo(pick.code, pick.word) }
        tracker.undoShortCode(checkNotNull(tracker.beforeBackspace("的", false)))
        assertNull(open().preferred("d"))
        assertFalse(pick.matches(TextCommitResult.ACCEPTED_HOST, "都"))
        assertTrue(pick.matches(TextCommitResult.ACCEPTED_HOST, "的"))
        live.change(pick.code, pick.word, false)
        repeat(300) { live.change("h", "好", false) }
        live.change("d", "都", false)
        val restart = open()
        val row = CandidateState(candidates = listOf("都", "的", "多"),
            candidateComments = listOf("dou", "de", "duo"), isComposing = true, engineRevision = 6)
        val ordered = row.promoteShortCode(checkNotNull(restart.preferred("d"))) { false }
        assertEquals("的", ordered.candidates.first())
        assertEquals(1, ordered.candidateActions.first().engineIndex)
        assertEquals("de", ordered.candidateComments.first())
        assertEquals("好", restart.preferred("h"))
        assertNull(restart.preferred("3"))
    }

    @Test fun immediatelyDeletedChoiceRevertsPromotionAndKeepsOlderVotes() {
        val live = open()
        repeat(3) { live.change("d", "的", false) }
        val undo = checkNotNull(live.recordWithUndo("d", "的"))
        assertEquals("的", live.preferred("d"))
        undo()
        assertNull(open().preferred("d"))
        live.change("d", "的", false)
        undo()
        assertEquals("的", open().preferred("d"))
    }

    @Test fun restartAndForgetAreIndependentOfFullSpellingsAndDigits() {
        val first = open()
        repeat(4) {
            first.change("d", "的", false)
            first.change("3", "都", false)
        }
        repeat(400) { first.change("dou", "都", false) }
        val next = open()
        assertEquals("的", next.preferred("d"))
        assertEquals("都", next.preferred("3"))
        assertTrue(next.change("d", "的", true))
        assertNull(open().preferred("d"))
        assertEquals("都", open().preferred("3"))
    }

    @Test fun recoveringOneSlotDoesNotWipeUnrelatedCloudKeysAndForgettingIsDurable() {
        val d=HabitFormat.Key('d','的')
        val w=HabitFormat.Key('w','我')
        val next=HabitFormat.Key('d','都')
        val previous=mapOf(d to 4,w to 2)
        val live=open()
        assertEquals(previous,live.shareable(previous))
        assertTrue(live.change("d","都",false))
        assertEquals(mapOf(w to 2,next to 1),open().shareable(previous))
        assertTrue(live.change("d","都",true))
        assertEquals(mapOf(w to 2),open().shareable(previous))
        assertEquals("[1]",disk.readText())
        assertNotNull(ShortCodePreference.decode(disk.readText()))
        val side=File(disk.parentFile,disk.name+".retired")
        assertTrue(side.isFile)
        assertTrue(side.length()<=66)
        val damaged=side.readBytes()
        damaged[32]='w'.code.toByte()
        side.writeBytes(damaged)
        assertEquals(previous,open().shareable(previous))
        assertTrue(disk.delete()) // synthetic store inside the Robolectric test only
        assertEquals(previous,open().shareable(previous))
    }

    @Test fun onlyDurableShortVotesCanChangeThePublishedShard() {
        val key=HabitFormat.Key('d','的')
        val jobs=ArrayDeque<Runnable>()
        val live=ShortCodeStore({disk},Executor { jobs.addLast(it) })
        jobs.removeFirst().run()
        val undo=live.recordWithUndo("d","的")!!
        assertNull(live.shareable(emptyMap()))
        jobs.removeFirst().run()
        val prior=mapOf(key to 1)
        assertEquals(prior,live.shareable(emptyMap()))
        undo()
        assertNull(live.shareable(prior))
        jobs.removeFirst().run()
        assertEquals(emptyMap<HabitFormat.Key,Int>(),open().shareable(prior))
    }

    @Test fun coldSelectionPreservesExistingVotesAndCoalescesWrites() {
        val first = open()
        repeat(3) { first.change("d", "的", false) }
        val jobs = ArrayDeque<Runnable>()
        val pending = ShortCodeStore({ disk }, Executor { jobs.addLast(it) })
        pending.change("d", "的", false)
        while (jobs.isNotEmpty()) jobs.removeFirst().run()
        assertEquals("的", open().preferred("d"))
        repeat(4) { pending.change("d", "都", false) }
        assertEquals("都", pending.preferred("d"))
        assertEquals(1, jobs.size)
        while (jobs.isNotEmpty()) jobs.removeFirst().run()
        assertEquals("都", open().preferred("d"))
    }

    @Test fun coldUndoablePickMergesWithDiskAndCanBeUndoneAfterLoading() {
        val previous = open()
        repeat(3) { previous.change("3", "的", false) }
        val jobs = ArrayDeque<Runnable>()
        val live = ShortCodeStore({ disk }, Executor { jobs.addLast(it) })
        val undo = checkNotNull(live.recordWithUndo("3", "的"))
        assertEquals(1, jobs.size)
        jobs.removeFirst().run()
        assertEquals("的", live.preferred("3"))
        while (jobs.isNotEmpty()) jobs.removeFirst().run()
        assertEquals("的", open().preferred("3"))
        undo()
        while (jobs.isNotEmpty()) jobs.removeFirst().run()
        assertNull(open().preferred("3"))
        assertEquals(3, open().ballot("3")["的"])
    }

    @Test fun deletionBeforeLoadCancelsOnlyThePendingPick() {
        val jobs = ArrayDeque<Runnable>()
        val live = ShortCodeStore({ disk }, Executor { jobs.addLast(it) })
        live.change("d", "的", false)
        val undo = checkNotNull(live.recordWithUndo("d", "的"))
        undo()
        undo()
        live.change("d", "都", false)
        while (jobs.isNotEmpty()) jobs.removeFirst().run()
        assertEquals(mapOf("的" to 1, "都" to 1), open().ballot("d"))
    }

    @Test fun repeatedStableChoicesDoNotQueueWritesButStillResetChallengers() {
        val jobs = ArrayDeque<Runnable>()
        val live = ShortCodeStore({ disk }, Executor { jobs.addLast(it) })
        jobs.removeFirst().run()
        repeat(4) { live.change("d", "的", false) }
        while (jobs.isNotEmpty()) jobs.removeFirst().run()
        repeat(500) {
            live.change("d", "的", false)
            live.recordWithUndo("d", "的")?.invoke()
        }
        assertTrue(jobs.isEmpty())
        repeat(3) { live.change("d", "都", false) }
        live.change("d", "的", false)
        live.change("d", "都", false)
        while (jobs.isNotEmpty()) jobs.removeFirst().run()
        assertEquals(mapOf("的" to 4, "都" to 1), open().ballot("d"))
    }

    @Test fun corruptFileIsNotOverwrittenByANewChoice() {
        disk.writeText("damaged")
        val session = open()
        repeat(5) { session.change("d", "的", false) }
        assertNull(session.preferred("d"))
        assertEquals("damaged", disk.readText())
    }

    @Test fun failureDoesNotDiscardTheFollowingSuccessfulWrite() {
        val parent = File(app.noBackupFilesDir, "blocked")
        parent.writeText("synthetic")
        val location = { File(parent, "sample.json") }
        val session = ShortCodeStore(location, direct)
        repeat(3) { session.change("d", "的", false) }
        assertTrue(parent.delete())
        assertTrue(parent.mkdir())
        session.change("d", "的", false)
        assertEquals("的", ShortCodeStore(location, direct).preferred("d"))
    }
}
