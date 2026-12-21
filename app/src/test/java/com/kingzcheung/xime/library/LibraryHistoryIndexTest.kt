package com.kingzcheung.xime.library
import org.junit.Assert.*
import org.junit.Test
import java.util.UUID

class LibraryHistoryIndexTest {
    @Test fun acknowledgedHistoryCompactsWithoutLosingAncestry() {
        val records=linkedMapOf<String,LibraryRecord>();val history=linkedMapOf<String,LibraryHistorical>();val uploaded=mutableSetOf<String>()
        var previous:LibraryRecord?=null;val id=UUID.randomUUID().toString()
        repeat(11000) { val r=LibraryRecord(id=id,kind="text",title="历史",text="v$it",parents=previous?.let{listOf(it.revision)}?:emptyList());records[r.revision]=r;uploaded.add(r.revision);previous=r }
        LibraryHistorical.compact(records,history,uploaded)
        assertEquals(1,records.size);assertEquals(10999,history.size);assertEquals("v10999",records.values.single().text)
        val r=records.values.single();val deleted=r.copy(revision=UUID.randomUUID().toString(),parents=listOf(r.revision),deleted=true);records[deleted.revision]=deleted;uploaded.add(deleted.revision)
        LibraryHistorical.compact(records,history,uploaded);assertTrue(records.isEmpty());assertEquals(11001,history.size)
    }
    @Test fun pendingRevisionsAreKeptUntilUploadAcknowledgesThem() {
        val a=LibraryRecord(kind="text",title="A");val b=a.copy(revision=UUID.randomUUID().toString(),parents=listOf(a.revision),text="B")
        val records=linkedMapOf(a.revision to a,b.revision to b);val h=linkedMapOf<String,LibraryHistorical>();val u=mutableSetOf<String>()
        LibraryHistorical.compact(records,h,u);assertEquals(2,records.size)
        u.add(a.revision);LibraryHistorical.compact(records,h,u);assertEquals(listOf(b),records.values.toList());assertEquals(a.id,h[a.revision]?.id)
    }
    @Test fun historicalParentsHideLateArrivingAncestorsButNotOtherItems() {
        val a=LibraryRecord(kind="text",title="A");val b=a.copy(revision=UUID.randomUUID().toString(),parents=listOf(a.revision));val other=LibraryRecord(kind="text",title="other")
        val h=mapOf(b.revision to LibraryHistorical.from(b));assertEquals(setOf(a.revision),LibraryHistorical.hidden(listOf(a,other),h))
        assertEquals(LibraryHistorical.from(a),LibraryHistorical.parse(LibraryHistorical.from(a).json()))
    }
}
