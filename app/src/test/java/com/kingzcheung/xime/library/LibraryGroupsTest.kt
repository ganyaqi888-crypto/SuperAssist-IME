package com.kingzcheung.xime.library

import org.junit.Assert.*
import org.junit.Test
import java.util.UUID

class LibraryGroupsTest {
    private fun group(type:String) = LibraryRecord(kind="category", title="工作", text=LibraryGroups.marker(type)).validate()
    private fun member(kind:String, group:LibraryRecord) = LibraryRecord(kind=kind, title="样例", category=group.id,
        hash=if(kind=="text") "" else "a".repeat(64), bytes=if(kind=="text") 0L else 12L).validate()
    @Test fun distinctGroupsAllowSameLabelAndRetainWireMarker() {
        val groups=LibraryGroups.types.map { group(it) }
        for (g in groups) {
            val copy=LibraryRecord.parse(g.json())
            val k=LibraryGroups.scope(g)
            assertEquals(g,copy)
            assertEquals(listOf(g),LibraryGroups.active(groups,k))
            assertEquals(g.id,LibraryGroups.assignment(groups,k,g.id))
            assertEquals("",LibraryGroups.assignment(groups,k,groups.first{it!=g}.id))
            assertTrue(runCatching{LibraryGroups.checkName(groups,k," 工作 ",null)}.isFailure)
            LibraryGroups.checkName(groups,k,"工作",g)
            LibraryGroups.checkName(groups-g,k,"工作",null)
        }
    }
    @Test fun legacyMixedMembershipCanBeReadAndRetainedButNotNewlyAssigned() {
        val g=group("text")
        val r=member("file",g)
        val groups=LibraryGroups.active(listOf(r,g),"file")
        assertEquals(listOf(g),groups)
        assertEquals(g.id,LibraryGroups.assignment(groups,"file",g.id,r))
        assertEquals("",LibraryGroups.assignment(groups,"file",g.id))
        assertEquals(emptyList<LibraryRecord>(),LibraryGroups.active(listOf(r,g),"image"))
    }
    @Test fun titleEditBeforeCategoryArrivalRetainsMembership() {
        for (kind in LibraryGroups.types) {
            val group=group(kind)
            val existing=member(kind,group)
            val stored=LibraryGroups.initial(emptyList(),kind,"",existing)
            assertEquals(group.id,stored)
            assertEquals("",LibraryGroups.initial(emptyList(),kind,group.id,null))
            val renamed=existing.copy(title="改标题",category=stored,revision=UUID.randomUUID().toString(),parents=listOf(existing.revision))
            val heads=LibraryRecord.heads(listOf(renamed,existing,group))
            assertEquals(group.id,heads.single { it.kind==kind }.category)
            assertEquals(listOf(group),LibraryGroups.active(heads,kind))
            assertEquals("",LibraryGroups.assignment(listOf(group),kind,"",existing))
        }
    }
    @Test fun deleteKeepsMembersAndRestoredHistoryDoesNotRestoreGroup() {
        val g=group("video")
        val r=member("video",g)
        val d=g.copy(revision=UUID.randomUUID().toString(),parents=listOf(g.revision),deleted=true,text="")
        val heads=LibraryRecord.heads(listOf(d,r,g))
        assertTrue(LibraryGroups.active(heads).isEmpty())
        assertEquals(r,heads.single{!it.deleted})
        assertEquals("",LibraryGroups.assignment(heads,"video",g.id,r))
    }
    @Test fun equalTimeTieBreakAndDeletedRevisionsAgreeWithDesktop() {
        val g=group("image")
        val a=g.copy(revision="a".repeat(8)+g.revision.drop(8),title="甲")
        val b=g.copy(revision="b".repeat(8)+g.revision.drop(8),title="乙")
        assertEquals(b,LibraryGroups.active(listOf(b,a)).single())
        assertEquals(b,LibraryGroups.active(listOf(a,b)).single())
        assertEquals(a,LibraryGroups.active(listOf(a,b.copy(deleted=true))).single())
        listOf("","未分组","全部分组","a\nb","a".repeat(61)).forEach {
            assertTrue(runCatching{LibraryGroups.checkName(emptyList(),"file",it,null)}.isFailure)
        }
    }
}
