package com.kingzcheung.xime.library
import android.app.Application
import androidx.test.core.app.ApplicationProvider
import org.junit.Assert.*
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config
import java.io.File
import java.security.MessageDigest
import java.util.UUID

@RunWith(RobolectricTestRunner::class)
@Config(sdk=[34],application=Application::class,shadows=[LibraryStoreIdentityTest.PosixAtomicRename::class])
class LibraryMigrationTest {
    private fun store(): LibraryStore {val app=ApplicationProvider.getApplicationContext<Application>();val id=UUID.randomUUID().toString();LibraryStore.selectSpace(app,id);return LibraryStore.get(app)}
    @Test fun copyingPreservesOldBindingAndSelectionAndIsIdempotent() {
        val old=store();val category=UUID.randomUUID().toString();old.bind("old-provider:test");old.save("text","原收藏",category,"原正文")
        val id=UUID.randomUUID().toString();val target=old.copyFavoritesToSpace(id)
        assertSame(old,LibraryStore.get(old.context));assertEquals(1,old.heads.value.size);assertEquals(1,target.heads.value.size)
        assertEquals("原正文",target.heads.value.single().text);assertEquals(category,target.heads.value.single().category)
        old.copyFavoritesToSpace(id);assertEquals(1,target.heads.value.size)
        target.bind("baidu:test");assertThrows(IllegalStateException::class.java){old.bind("baidu:test")}
    }
    @Test fun copiedCategoryReferencesPointToCopiedCategoryAndRemainIdempotent() {
        val old=store();val cat=LibraryRecord(kind="category",title="分类");old.merge(listOf(cat))
        old.save("text","收藏",cat.id,"正文")
        val id=UUID.randomUUID().toString();val target=old.copyFavoritesToSpace(id)
        val copiedCat=target.heads.value.single { it.kind=="category" }
        assertEquals(copiedCat.id,target.heads.value.single { it.kind=="text" }.category)
        old.copyFavoritesToSpace(id);assertEquals(2,target.heads.value.size)
        assertEquals(cat.id,old.heads.value.single { it.kind=="text" }.category)
    }
    @Test fun absentAttachmentFailsWithoutSwitchingOrCreatingRecords() {
        val old=store();val r=LibraryRecord(kind="file",title="missing",filename="missing.txt",mime="text/plain",hash="a".repeat(64),bytes=12)
        old.merge(listOf(r));val id=UUID.randomUUID().toString()
        assertThrows(IllegalStateException::class.java){old.copyFavoritesToSpace(id)}
        assertSame(old,LibraryStore.get(old.context));assertEquals(1,old.heads.value.size)
        assertEquals(0,LibraryStore.openSpace(old.context,id).heads.value.size)
    }
    @Test fun copiedAttachmentIsIndependentAndHashVerified() {
        val old=store();val bytes="synthetic attachment".toByteArray();val hash=MessageDigest.getInstance("SHA-256").digest(bytes).joinToString(""){"%02x".format(it)}
        val r=LibraryRecord(kind="file",title="attachment",filename="test.txt",mime="text/plain",hash=hash,bytes=bytes.size.toLong())
        File(old.attachmentDir,hash).writeBytes(bytes);old.merge(listOf(r))
        val target=old.copyFavoritesToSpace(UUID.randomUUID().toString());val copy=target.heads.value.single()
        assertNotEquals(old.file(r)!!.canonicalPath,target.file(copy)!!.canonicalPath)
        old.file(r)!!.delete();assertArrayEquals(bytes,target.file(copy)!!.readBytes())
    }
    @Test fun corruptAttachmentLeavesOldLibraryAndNoCommittedTarget() {
        val old=store();val bytes="wrong hash".toByteArray();val r=LibraryRecord(kind="file",title="corrupt",filename="test.txt",mime="text/plain",hash="b".repeat(64),bytes=bytes.size.toLong())
        File(old.attachmentDir,r.hash).writeBytes(bytes);old.merge(listOf(r));val id=UUID.randomUUID().toString()
        assertThrows(IllegalStateException::class.java){old.copyFavoritesToSpace(id)}
        assertSame(old,LibraryStore.get(old.context));assertTrue(old.file(r)!!.exists());assertEquals(0,LibraryStore.openSpace(old.context,id).heads.value.size)
    }
}
