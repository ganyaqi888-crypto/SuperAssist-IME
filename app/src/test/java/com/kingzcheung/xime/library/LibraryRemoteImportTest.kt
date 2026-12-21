package com.kingzcheung.xime.library
import org.junit.Assert.*
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import java.util.UUID

class LibraryRemoteImportTest {
    @get:Rule val temp=TemporaryFolder()
    @Test fun freshLongTextRestoreDoesNotDependOnUuidOrder() {
        val id=UUID.randomUUID().toString();val chain=(0 until 1024).map{i->LibraryRecord(id=id,revision="00000000-0000-0000-0000-"+((i%2)*512+i/2).toString().padStart(12,'0'),kind="text",title="恢复",text="汉".repeat(32000))}.toMutableList()
        for(i in 1 until chain.size)chain[i]=chain[i].copy(parents=listOf(chain[i-1].revision))
        val folder=temp.newFolder();val stage=LibraryRemoteImport(folder)
        chain.sortedBy{it.revision}.chunked(64).forEach{batch->batch.forEach(stage::add)}
        val r=stage.resolve(emptyMap(),true);assertEquals(listOf(chain.last()),r.heads);assertEquals(1023,r.historical.size)
        val resumed=LibraryRemoteImport(folder);chain.sortedBy{it.revision}.forEach{resumed.add(resumed.cached(it.revision)!!)}
        assertEquals(r,resumed.resolve(emptyMap(),true));stage.clear();assertTrue(folder.listFiles()!!.isEmpty())
    }
}
