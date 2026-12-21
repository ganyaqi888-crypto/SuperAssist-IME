package com.kingzcheung.xime.library
import android.app.Application
import androidx.test.core.app.ApplicationProvider
import kotlinx.coroutines.*
import org.junit.Assert.*
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config
import java.util.UUID
import java.io.File
import org.json.JSONObject

@RunWith(RobolectricTestRunner::class)
@Config(sdk=[34],application=Application::class,shadows=[LibraryStoreIdentityTest.PosixAtomicRename::class])
class LibraryStoreIdentityTest {
    // Android uses POSIX rename-over-existing. On this Windows JVM File.renameTo leaves
    // catalog.json.new behind, so model only this platform primitive, not Store or AtomicFile writes.
    @org.robolectric.annotation.Implements(android.util.AtomicFile::class)
    class PosixAtomicRename {
        companion object {
            @JvmStatic @org.robolectric.annotation.Implementation
            fun rename(source:File,target:File) { java.nio.file.Files.move(source.toPath(),target.toPath(),java.nio.file.StandardCopyOption.REPLACE_EXISTING) }
        }
    }
    class AttachmentProvider:android.content.ContentProvider() {
        override fun onCreate()=true
        override fun getType(uri:android.net.Uri)="video/mp4"
        override fun query(uri:android.net.Uri,projection:Array<out String>?,selection:String?,args:Array<out String>?,sort:String?)=
            android.database.MatrixCursor(arrayOf(android.provider.OpenableColumns.DISPLAY_NAME,android.provider.OpenableColumns.SIZE)).apply { addRow(arrayOf<Any>("duplicate.mp4",4L)) }
        override fun insert(uri:android.net.Uri,values:android.content.ContentValues?)=null
        override fun update(uri:android.net.Uri,values:android.content.ContentValues?,selection:String?,args:Array<out String>?)=0
        override fun delete(uri:android.net.Uri,selection:String?,args:Array<out String>?)=0
    }
    @Test fun repeatedShareRestoresMissingCloudAttachmentWithoutDuplicatingRecord()=runBlocking {
        val app=ApplicationProvider.getApplicationContext<Application>()
        val space=UUID.randomUUID().toString();LibraryStore.selectSpace(app,space)
        val store=withContext(Dispatchers.IO){LibraryStore.get(app)}
        val bytes=byteArrayOf(1,2,3,4)
        val hash=java.security.MessageDigest.getInstance("SHA-256").digest(bytes).joinToString(""){"%02x".format(it)}
        val cloud=LibraryRecord(kind="video",title="duplicate.mp4",filename="duplicate.mp4",mime="video/mp4",hash=hash,bytes=4)
        store.merge(listOf(cloud),setOf(cloud.revision));assertNull(store.file(cloud))
        val provider=AttachmentProvider();provider.attachInfo(app,android.content.pm.ProviderInfo().apply{authority="test.attachment"})
        org.robolectric.shadows.ShadowContentResolver.registerProviderInternal("test.attachment",provider)
        val uri=android.net.Uri.parse("content://test.attachment/duplicate.mp4")
        org.robolectric.Shadows.shadowOf(app.contentResolver).registerInputStream(uri,java.io.ByteArrayInputStream(bytes))
        val imported=withContext(Dispatchers.IO){store.import(uri,"",deduplicate=true)}
        assertEquals(cloud.revision,imported.revision);assertEquals(1,store.heads.value.size)
        assertArrayEquals(bytes,store.file(imported)!!.readBytes())
        assertTrue(store.attachmentDir.listFiles().orEmpty().none{it.name.startsWith(".import-")})
    }
    @Test fun oldPendingWriteAndCurrentEditSurviveSpaceRoundTrip()=runBlocking {
        val app=ApplicationProvider.getApplicationContext<Application>();val a=UUID.randomUUID().toString();val b=UUID.randomUUID().toString()
        LibraryStore.selectSpace(app,a);val old=withContext(Dispatchers.IO){LibraryStore.get(app)};val release=CompletableDeferred<Unit>()
        val pending=async(Dispatchers.IO){release.await();old.save("text","稍后完成的旧任务","", "旧任务内容")}
        LibraryStore.selectSpace(app,b);withContext(Dispatchers.IO){LibraryStore.get(app)};LibraryStore.selectSpace(app,a)
        val current=withContext(Dispatchers.IO){LibraryStore.get(app)};assertSame(old,current);release.complete(Unit);pending.await()
        withContext(Dispatchers.IO){current.save("text","切回后新增","","新内容")}
        val json=JSONObject(File(app.noBackupFilesDir,"ReplyLibrary-$a/catalog.json").readText());assertEquals("in-memory records",2,current.all().size);assertEquals("heads",2,current.heads.value.size);val pendingFile=File(app.noBackupFilesDir,"ReplyLibrary-$a/catalog.json.new");assertEquals("base records; pending atomic file exists=${pendingFile.exists()} pending records=${if(pendingFile.exists())JSONObject(pendingFile.readText()).getJSONArray("records").length() else -1}",2,json.getJSONArray("records").length())
    }
}
