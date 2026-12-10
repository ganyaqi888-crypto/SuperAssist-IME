package com.kingzcheung.xime.library

import org.junit.Assert.*
import org.junit.Test

class LibraryMediaStorePolicyTest {
    @Test fun `interrupted publication remains tracked instead of being deleted as an incomplete copy`() {
        assertEquals(LibraryMediaStorePolicy.CleanupAction.KEEP,
            LibraryMediaStorePolicy.cleanupAction(true, false, false, true, true, false))
        assertEquals(LibraryMediaStorePolicy.CleanupAction.KEEP,
            LibraryMediaStorePolicy.cleanupAction(true, false, true, true, false, false))
    }

    @Test fun `only an actually pending owned incomplete row is immediately reclaimable`() {
        assertEquals(LibraryMediaStorePolicy.CleanupAction.DELETE,
            LibraryMediaStorePolicy.cleanupAction(true, true, false, true, false, false))
        assertEquals(LibraryMediaStorePolicy.CleanupAction.FORGET,
            LibraryMediaStorePolicy.cleanupAction(true, true, false, false, true, true))
    }

    @Test fun `published copies retain the full hold period and protect edits`() {
        assertEquals(LibraryMediaStorePolicy.CleanupAction.KEEP,
            LibraryMediaStorePolicy.cleanupAction(false, false, false, true, true, true))
        assertEquals(LibraryMediaStorePolicy.CleanupAction.DELETE,
            LibraryMediaStorePolicy.cleanupAction(false, false, true, true, true, true))
        assertEquals(LibraryMediaStorePolicy.CleanupAction.FORGET,
            LibraryMediaStorePolicy.cleanupAction(false, false, true, true, false, true))
        assertEquals(LibraryMediaStorePolicy.CleanupAction.FORGET,
            LibraryMediaStorePolicy.cleanupAction(false, false, true, true, true, false))
        assertEquals(LibraryMediaStorePolicy.CleanupAction.KEEP,
            LibraryMediaStorePolicy.cleanupAction(false, true, true, true, true, true))
    }

    @Test fun `zero row delete requires a confirmed absent row before dropping its registry entry`() {
        assertFalse(LibraryMediaStorePolicy.deletionConfirmed(0, false))
        assertFalse(LibraryMediaStorePolicy.deletionConfirmed(-1, false))
        assertTrue(LibraryMediaStorePolicy.deletionConfirmed(0, true))
        assertTrue(LibraryMediaStorePolicy.deletionConfirmed(1, false))
    }

    @Test fun `second public copy reserves disk space independently of private staging quota`() {
        val incoming = 512L * 1024 * 1024
        val reserve = 32L * 1024 * 1024
        assertFalse(LibraryMediaStorePolicy.hasDiskSpace(reserve, incoming))
        assertFalse(LibraryMediaStorePolicy.hasDiskSpace(incoming + reserve - 1, incoming))
        assertTrue(LibraryMediaStorePolicy.hasDiskSpace(incoming + reserve, incoming))
        assertFalse(LibraryMediaStorePolicy.hasDiskSpace(0, 1))
        assertFalse(LibraryMediaStorePolicy.hasDiskSpace(Long.MAX_VALUE, Long.MAX_VALUE))
    }

    @Test fun `compatibility remains limited to the tested receiver and OEM generation`() {
        assertTrue(LibraryMediaStorePolicy.applies("Xiaomi", "xiaomi", 36, "com.tencent.mm", "application/pdf"))
        assertTrue(LibraryMediaStorePolicy.applies("other", "POCO", 36, "com.tencent.mm", "video/mp4"))
        assertFalse(LibraryMediaStorePolicy.applies("Xiaomi", "xiaomi", 35, "com.tencent.mm", "video/mp4"))
        assertFalse(LibraryMediaStorePolicy.applies("OnePlus", "OnePlus", 36, "com.tencent.mm", "video/mp4"))
        assertFalse(LibraryMediaStorePolicy.applies("Xiaomi", "xiaomi", 36, "com.example.editor", "video/mp4"))
        assertFalse(LibraryMediaStorePolicy.applies("Xiaomi", "xiaomi", 36, "com.tencent.mm", "image/png"))
    }

    @Test fun `registry accepts only exact primary media item addresses`() {
        assertTrue(LibraryMediaStorePolicy.isOwnedItemUri("content://media/external_primary/video/media/123"))
        assertTrue(LibraryMediaStorePolicy.isOwnedItemUri("content://media/external_primary/downloads/456"))
        listOf("content://media/external_primary/downloads", "content://media/external_primary/downloads/0",
            "content://media/external_primary/downloads/-1", "content://media/external_primary/downloads/1?x=2",
            "content://media/external_primary/downloads/1#x", "content://media/external_primary/downloads/../1",
            "content://other/external_primary/downloads/1", "file:///external_primary/downloads/1",
            "content://media/external/downloads/1", "content://media/external_primary/file/1").forEach {
            assertFalse(it, LibraryMediaStorePolicy.isOwnedItemUri(it))
        }
    }

    @Test fun `distinct file identities cannot collide in the same display name folder`() {
        val first = LibraryMediaStorePolicy.relativePath("a".repeat(64), true)
        val second = LibraryMediaStorePolicy.relativePath("b".repeat(64), true)
        assertNotEquals(first, second)
        assertEquals("Movies/SuperAssist-Delivery/${"a".repeat(64)}/", first)
        assertTrue(LibraryMediaStorePolicy.relativePath("a".repeat(64), false).startsWith("Download/"))
        assertThrows(IllegalArgumentException::class.java) { LibraryMediaStorePolicy.relativePath("../outside", false) }
    }

    @Test fun `retention never shortens on a backward clock change`() {
        assertFalse(LibraryMediaStorePolicy.isExpired(1000, 999))
        assertFalse(LibraryMediaStorePolicy.isExpired(1000, 1000 + LibraryMediaStorePolicy.RETENTION_MS - 1))
        assertTrue(LibraryMediaStorePolicy.isExpired(1000, 1000 + LibraryMediaStorePolicy.RETENTION_MS))
    }

    @Test fun `quota refuses count byte and invalid size limits without eviction`() {
        assertTrue(LibraryMediaStorePolicy.hasCapacity(emptyList(), LibraryMediaStorePolicy.MAX_BYTES))
        assertFalse(LibraryMediaStorePolicy.hasCapacity(listOf(1), LibraryMediaStorePolicy.MAX_BYTES))
        assertFalse(LibraryMediaStorePolicy.hasCapacity(List(LibraryMediaStorePolicy.MAX_FILES) { 1 }, 1))
        assertFalse(LibraryMediaStorePolicy.hasCapacity(listOf(-1), 1))
        assertFalse(LibraryMediaStorePolicy.hasCapacity(emptyList(), Long.MAX_VALUE))
        assertFalse(LibraryMediaStorePolicy.hasCapacity(emptyList(), 0))
    }
}
