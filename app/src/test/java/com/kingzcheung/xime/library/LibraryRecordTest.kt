package com.kingzcheung.xime.library

import org.junit.Assert.*
import org.junit.Test
import java.io.File
import java.util.UUID

class LibraryRecordTest {
    private fun revision(old:LibraryRecord,deleted:Boolean=false)=old.copy(revision=UUID.randomUUID().toString(),parents=listOf(old.revision),deleted=deleted,time=old.time+1)
    @Test fun concurrentEditsAreBothRetainedRegardlessOfMergeOrder() {
        val a=LibraryRecord(kind="text",title="报价",text="A");val b=revision(a).copy(text="B");val c=revision(a).copy(text="C")
        assertEquals(setOf(b,c),LibraryRecord.heads(listOf(a,b,c)).toSet())
        assertEquals(setOf(b,c),LibraryRecord.heads(listOf(c,a,b)).toSet())
    }
    @Test fun concurrentDeleteDoesNotEraseAnotherDevicesEdit() {
        val a=LibraryRecord(kind="text",title="条目");val b=revision(a,true);val c=revision(a).copy(text="离线修改")
        assertEquals(listOf(c),LibraryRecord.heads(listOf(a,b,c)).filterNot{it.deleted})
    }
    @Test fun deleteTombstoneSurvivesReplayOfOldData() {
        val a=LibraryRecord(kind="text",title="条目");val b=revision(a,true)
        assertTrue(LibraryRecord.heads(listOf(b,a)).single().deleted)
    }
    @Test fun unrelatedParentsCannotHideAnotherItem() {
        val a=LibraryRecord(kind="text",title="A");val b=LibraryRecord(kind="text",title="B",parents=listOf(a.revision))
        assertEquals(2,LibraryRecord.heads(listOf(a,b)).size)
    }
    @Test fun roundTripKeepsUnicodeAndRevisionLinks() {
        val a=LibraryRecord(kind="text",title="售后 / 安装",text="你好\n第二行");val b=revision(a)
        assertEquals(b,LibraryRecord.parse(b.json()))
    }
    @Test fun pathTraversalAndOversizedMetadataRejected() {
        val a=LibraryRecord(kind="file",title="文件",hash="../secrets",bytes=1)
        assertThrows(IllegalArgumentException::class.java){a.validate()}
        assertThrows(IllegalArgumentException::class.java){a.copy(hash="a".repeat(64),bytes=LibraryRecord.MAX_ATTACHMENT+1).validate()}
        assertThrows(IllegalArgumentException::class.java){LibraryRecord(kind="text",title="x",revision="../../x").validate()}
    }
    @Test fun downloadsVerifyHashAndLengthBeforeAccepting() {
        val dir=kotlin.io.path.createTempDirectory().toFile();val f=File(dir,"test")
        try {
            val bytes="attachment".toByteArray();val (hash,size)=LibraryStore.copyChecked(bytes.inputStream(),f)
            assertEquals(bytes.size.toLong(),size)
            LibraryStore.copyChecked(bytes.inputStream(),f,hash,size)
            assertThrows(IllegalStateException::class.java){LibraryStore.copyChecked("corrupt".byteInputStream(),f,hash,size)}
            assertThrows(IllegalArgumentException::class.java){LibraryStore.copyChecked(bytes.inputStream(),f,hash,1)}
        } finally {f.delete();dir.delete()}
    }
}
