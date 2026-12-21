package com.kingzcheung.xime.settings

import org.junit.Assert.*
import org.junit.Test
import java.io.ByteArrayOutputStream
import java.util.zip.ZipEntry
import java.util.zip.ZipOutputStream

class PersonalSettingsBackupTest {
    private fun zip(entries: Map<String, String>, time: Long = 1_700_000_000_000): ByteArray =
        ByteArrayOutputStream().also { output ->
            ZipOutputStream(output).use { zip ->
                entries.forEach { (name, content) ->
                    zip.putNextEntry(ZipEntry(name).apply { this.time = time })
                    zip.write(content.toByteArray()); zip.closeEntry()
                }
            }
        }.toByteArray()
    private val settings = BackupManager.META_PREFIX + "settings.json"
    private val manifest = BackupManager.META_PREFIX + "manifest.json"

    @Test fun `timestamp and object order do not trigger duplicate uploads`() {
        val a = zip(linkedMapOf(manifest to """{"format":2,"createdAt":1}""", settings to """{"a":{"t":"i","v":3},"b":{"t":"b","v":true}}"""))
        val b = zip(linkedMapOf(settings to """{"b":{"v":true,"t":"b"},"a":{"v":3,"t":"i"}}""", manifest to """{"createdAt":9,"format":2}"""), 1_800_000_000_000)
        assertEquals(PersonalSettingsFingerprint.of(a), PersonalSettingsFingerprint.of(b))
    }
    @Test fun `string sets have stable identity regardless of iteration order`() {
        val a = zip(mapOf(settings to """{"enabled":{"t":"ss","v":["b","a"]}}"""))
        val b = zip(mapOf(settings to """{"enabled":{"v":["a","b"],"t":"ss"}}"""))
        assertEquals(PersonalSettingsFingerprint.of(a), PersonalSettingsFingerprint.of(b))
    }
    @Test fun `actual preference changes upload a new snapshot`() {
        val a = zip(mapOf(settings to """{"height":{"t":"i","v":280}}"""))
        val b = zip(mapOf(settings to """{"height":{"t":"i","v":360}}"""))
        assertNotEquals(PersonalSettingsFingerprint.of(a), PersonalSettingsFingerprint.of(b))
    }
    @Test fun `file changes and deletions both change the identity`() {
        val a = zip(mapOf(settings to "{}", "default.custom.yaml" to "a: 1"))
        val b = zip(mapOf(settings to "{}", "default.custom.yaml" to "a: 2"))
        val c = zip(mapOf(settings to "{}"))
        assertNotEquals(PersonalSettingsFingerprint.of(a), PersonalSettingsFingerprint.of(b))
        assertNotEquals(PersonalSettingsFingerprint.of(a), PersonalSettingsFingerprint.of(c))
    }
    @Test fun `clipboard never affects automatic settings identity`() {
        val a = zip(mapOf(settings to "{}"))
        val b = zip(mapOf(settings to "{}", BackupManager.CLIPBOARD_ENTRY to "sensitive clipboard"))
        assertEquals(PersonalSettingsFingerprint.of(a), PersonalSettingsFingerprint.of(b))
    }
    @Test fun `each phone has its own stable automatic backup path`() {
        val one = "a1111111-2222-3333-4444-555555555555"
        val two = "b1111111-2222-3333-4444-555555555555"
        assertEquals(PersonalSettingsBackup.automaticName("Phone", one), PersonalSettingsBackup.automaticName("Phone", one))
        assertNotEquals(PersonalSettingsBackup.automaticName("Phone", one), PersonalSettingsBackup.automaticName("Phone", two))
        assertEquals("自动 · Phone", PersonalSettingsBackup.displayName(PersonalSettingsBackup.automaticName("Phone", one)))
    }
    @Test fun `device label cannot escape backup directory`() {
        val name = PersonalSettingsBackup.automaticName("a/../b\\c\n", "11111111-2222-3333-4444-555555555555")
        assertFalse(name.contains('/')); assertFalse(name.contains('\\')); assertFalse(name.any { it.isISOControl() })
    }
    @Test fun `legacy manual backups keep readable labels`() {
        assertEquals("一加 12", PersonalSettingsBackup.displayName("超级助手输入法个性设置-2026-12-10-132800-一加 12-d26fa68b.zip"))
    }
}
