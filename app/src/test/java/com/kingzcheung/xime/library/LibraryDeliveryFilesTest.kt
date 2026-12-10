package com.kingzcheung.xime.library

import org.junit.Assert.*
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import java.io.File

class LibraryDeliveryFilesTest {
    @get:Rule val temp = TemporaryFolder()
    private fun source(name: String, bytes: ByteArray = byteArrayOf(1, 2, 3)) = temp.newFile(name).also { it.writeBytes(bytes) }

    @Test fun `delivery copy retains extension and bytes without changing the source`() {
        val source = source("a".repeat(64)); val root = temp.newFolder("delivery")
        val cached = LibraryDeliveryFiles.prepareFile(root, source, "资料.pdf", "application/pdf", 1000, minFreeBytes = 0)
        assertEquals("资料.pdf", cached.name)
        assertArrayEquals(source.readBytes(), cached.readBytes())
        assertEquals("a".repeat(64), source.name)
        assertEquals("application/pdf", File(cached.parentFile, ".mime").readText())
    }

    @Test fun `repeat delivery reuses bytes and extends retention without multiplying cache entries`() {
        val source = source("video"); val root = temp.newFolder("delivery")
        val first = LibraryDeliveryFiles.prepareFile(root, source, "video.mp4", "video/mp4", 1000, minFreeBytes = 0)
        val next = LibraryDeliveryFiles.prepareFile(root, source, "video.mp4", "video/mp4", 2000, maxFiles = 1, minFreeBytes = 0)
        assertEquals(first, next); assertEquals(2000, next.parentFile.lastModified())
        assertEquals(1, root.listFiles()!!.size)
    }

    @Test fun `cache limit never evicts a recent attachment awaiting confirmation`() {
        val root = temp.newFolder("delivery"); val a = source("a"); val b = source("b")
        val first = LibraryDeliveryFiles.prepareFile(root, a, "a.pdf", "application/pdf", 1000, maxFiles = 1, minFreeBytes = 0)
        assertThrows(LibraryDeliveryFiles.Unavailable::class.java) {
            LibraryDeliveryFiles.prepareFile(root, b, "b.mp4", "video/mp4", 2000, maxFiles = 1, minFreeBytes = 0)
        }
        assertTrue(first.isFile); assertArrayEquals(a.readBytes(), first.readBytes()); assertTrue(b.isFile)
    }

    @Test fun `only expired copies are revoked and removed and original library files survive`() {
        val root = temp.newFolder("delivery"); val a = source("a"); val b = source("b")
        val first = LibraryDeliveryFiles.prepareFile(root, a, "a.pdf", "application/pdf", 1000, retentionMs = 500, minFreeBytes = 0)
        val revoked = mutableListOf<File>()
        val second = LibraryDeliveryFiles.prepareFile(root, b, "b.mp4", "video/mp4", 2000, retentionMs = 500,
            maxFiles = 1, minFreeBytes = 0, onExpire = { revoked += it })
        assertEquals(listOf(first), revoked); assertFalse(first.exists()); assertTrue(second.isFile)
        assertTrue(a.isFile); assertTrue(b.isFile)
    }

    @Test fun `space budget refuses a new copy while retaining recent granted content`() {
        val root = temp.newFolder("delivery"); val a = source("a", ByteArray(70)); val b = source("b", ByteArray(40))
        val first = LibraryDeliveryFiles.prepareFile(root, a, "a.pdf", "application/pdf", 1000, maxBytes = 100, minFreeBytes = 0)
        assertThrows(LibraryDeliveryFiles.Unavailable::class.java) {
            LibraryDeliveryFiles.prepareFile(root, b, "b.pdf", "application/pdf", 2000, maxBytes = 100, minFreeBytes = 0)
        }
        assertTrue(first.isFile)
    }

    @Test fun `safe names strip path components and retain unicode extension within byte limit`() {
        assertEquals("report.pdf", LibraryDeliveryFiles.safeFilename("../../report.pdf", null))
        assertEquals("video.mp4", LibraryDeliveryFiles.safeFilename("video", "mp4"))
        val name = LibraryDeliveryFiles.safeFilename("客户😀".repeat(100) + ".pdf", null)
        assertTrue(name.endsWith(".pdf")); assertTrue(name.toByteArray().size <= 200)
        assertFalse(name.contains('\uFFFD'))
    }

    @Test fun `preparation cannot write a caller supplied path outside its cache folder`() {
        val root = temp.newFolder("delivery")
        assertThrows(IllegalArgumentException::class.java) {
            LibraryDeliveryFiles.prepareFile(root, source("a"), "../outside.pdf", "application/pdf", 1000)
        }
        assertFalse(File(root, "outside.pdf").exists())
    }

    @Test fun `temporary delivery copies never enter either native settings backup mode`() {
        val appFiles = temp.newFolder("app-files")
        val root = File(appFiles, LibraryDeliveryFiles.DIRECTORY)
        LibraryDeliveryFiles.prepareFile(root, source("a"), "a.pdf", "application/pdf", 1000, minFreeBytes = 0)
        val rime = File(appFiles, "rime").apply { mkdir() }
        File(rime, "xime.custom.yaml").writeText("patch: {}")
        listOf(false, true).forEach { personal ->
            val names = com.kingzcheung.xime.settings.BackupManager.localBackupFiles(appFiles, personal).map { it.first }
            assertEquals(listOf("xime.custom.yaml"), names)
        }
    }
}
