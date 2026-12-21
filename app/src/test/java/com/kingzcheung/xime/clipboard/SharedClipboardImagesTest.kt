package com.kingzcheung.xime.clipboard
import org.junit.Assert.*
import org.junit.Test
class SharedClipboardImagesTest {
    private fun image(id: String, hash: String, time: Long = 1) = ClipboardImage("content://fixture/$id","image/png",time,sha256=hash)
    @Test fun receivedImageAppearsWithoutMediaPermission() {
        val remote=image("remote","aaa")
        assertEquals(listOf(remote),mergeSharedClipboardImages(emptyList(),listOf(remote),emptySet(),emptySet()))
    }
    @Test fun localAndRemoteSameBytesAppearOnce() {
        val local=image("local","aaa");val remote=image("remote","aaa",2)
        assertEquals(listOf(remote),mergeSharedClipboardImages(listOf(local),listOf(remote),emptySet(),emptySet()))
    }
    @Test fun pinnedCopyWinsAndHiddenSharedItemsStayHidden() {
        val local=image("local","aaa");val remote=image("remote","aaa",2);val hidden=image("hidden","bbb")
        assertEquals(listOf(local),mergeSharedClipboardImages(listOf(local),listOf(remote,hidden),setOf("image:${local.uri}"),setOf(hidden.uri)))
    }
    @Test fun sharedImagesRespectRecentBudget() {
        val remote=(1..70).map { image("$it","$it",it.toLong()) }
        assertEquals(50,mergeSharedClipboardImages(emptyList(),remote,emptySet(),emptySet()).size)
    }
}
