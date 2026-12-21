package com.kingzcheung.xime.library
import org.junit.Test
import org.junit.Assert.*
import org.json.JSONObject
import java.io.File
import java.util.UUID
class ClipboardArchivePolicyTest {
    private val now=2_000_000_000_000L
    private fun record()=LibraryRecord(kind="file",title="测试文件",hash="a".repeat(64),bytes=3,time=now-100*86_400_000L)
    @Test fun defaultNeverExpires() {val r=record();assertTrue(ClipboardArchivePolicy.expiredIds(listOf(r),setOf(r.revision),0,emptySet(),now).isEmpty())}
    @Test fun oldUploadedItemExpires() {val r=record();assertEquals(setOf(r.id),ClipboardArchivePolicy.expiredIds(listOf(r),setOf(r.revision),30,emptySet(),now))}
    @Test fun pendingUploadIsProtected() {val r=record();assertTrue(ClipboardArchivePolicy.expiredIds(listOf(r),emptySet(),30,emptySet(),now).isEmpty())}
    @Test fun recentConcurrentRevisionProtectsWholeItem() {val r=record();val b=r.copy(revision=UUID.randomUUID().toString(),time=now);assertTrue(ClipboardArchivePolicy.expiredIds(listOf(r,b),setOf(r.revision,b.revision),30,emptySet(),now).isEmpty())}
    @Test fun offlineCopyIsProtected() {val r=record();assertTrue(ClipboardArchivePolicy.expiredIds(listOf(r),setOf(r.revision),30,setOf(r.hash),now).isEmpty())}
    @Test fun futureOrInvalidClockCannotDelete() {val r=record();for(t in listOf(-1L,0L,now+1)){val b=r.copy(time=t);assertTrue(ClipboardArchivePolicy.expiredIds(listOf(b),setOf(b.revision),30,emptySet(),now).isEmpty())}}
    @Test fun exactBoundaryDoesNotDeleteYet() {val r=record().copy(time=now-30*86_400_000L);assertTrue(ClipboardArchivePolicy.expiredIds(listOf(r),setOf(r.revision),30,emptySet(),now).isEmpty())}
    @Test fun unknownPolicyDoesNotDelete() {val r=record();for(days in listOf(-1,365,Int.MAX_VALUE)){assertTrue(ClipboardArchivePolicy.expiredIds(listOf(r),setOf(r.revision),days,emptySet(),now).isEmpty())}}
    @Test fun categoryIsNotTemporaryContent() {val r=LibraryRecord(kind="category",title="常用",time=now-100*86_400_000L);assertTrue(ClipboardArchivePolicy.expiredIds(listOf(r),setOf(r.revision),30,emptySet(),now).isEmpty())}
    @Test fun windowsSerializerProducesAndroidCompatibleRecord() {
        val path=System.getenv("SUPERASSIST_LIBRARY_FIXTURE") ?: return
        val record=LibraryRecord.parse(JSONObject(File(path).readText()))
        assertEquals("跨端资料：你好 🌏",record.title);assertEquals("第一行\n第二行",record.text)
        assertEquals(1796900000000L,record.time);assertEquals(record,LibraryRecord.parse(record.json()))
    }
}
