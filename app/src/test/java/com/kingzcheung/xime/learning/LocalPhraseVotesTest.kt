package com.kingzcheung.xime.learning

import java.io.File
import java.util.concurrent.Executor
import org.junit.Assert.*
import org.junit.Test

class LocalPhraseVotesTest {
    private val words = PhraseBook(File("src/learning/assets/habits/phrase-v1.tsv").readBytes())
    private val jobs = ArrayDeque<Runnable>()
    private var disk: ByteArray? = null
    private var writes = 0
    private fun drain() { while (jobs.isNotEmpty()) jobs.removeFirst().run() }
    private fun open() = LocalPhraseVotes(Executor { jobs.addLast(it) }, { words }, { disk },
        { disk = it; writes++ }).also { drain() }

    @Test fun numericAndFullKeyboardChoicesRemainLocalAndReversible() {
        val prefs = open()
        assertNull(prefs.edit("abcdef","客户私信",false))
        val undo = checkNotNull(prefs.edit("2672432486","安排发货",false))
        drain()
        assertEquals("安排发货",prefs.preferred("anpaifahuo"))
        undo()
        drain()
        assertNull(open().preferred("2672432486"))
        repeat(10000) { prefs.edit("anpaifahuo","安排发货",false) }
        drain()
        assertEquals(3,writes)
        assertFalse(disk!!.decodeToString().contains("安排发货"))
        val restored = open()
        assertEquals("安排发货",restored.preferred("2672432486"))
        restored.edit("anpaifahuo","安排发货",true)
        drain()
        assertNull(open().preferred("2672432486"))
    }

    @Test fun corruptStoreIsNeverOverwritten() {
        disk = byteArrayOf(4)
        val prefs = open()
        assertNull(prefs.edit("bd","表单",false))
        drain()
        assertEquals(0,writes)
    }
}