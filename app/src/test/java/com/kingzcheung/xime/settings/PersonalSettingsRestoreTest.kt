package com.kingzcheung.xime.settings

import org.json.JSONObject
import org.junit.Assert.*
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import java.io.ByteArrayOutputStream
import java.util.zip.ZipEntry
import java.util.zip.ZipOutputStream

class PersonalSettingsRestoreTest {
    @get:Rule val temp = TemporaryFolder()
    private fun replacement(name: String, source: String, local: String) = JSONObject(
        PersonalSettingsPreferences.replacement(name, source.toByteArray(), local.toByteArray()).toString(Charsets.UTF_8))
    private fun zip(entries: Map<String, String>): ByteArray = ByteArrayOutputStream().also { output ->
        ZipOutputStream(output).use { z -> entries.forEach { (name, text) ->
            z.putNextEntry(ZipEntry(name)); z.write(text.toByteArray()); z.closeEntry()
        } }
    }.toByteArray()

    @Test fun `profile defaults remove target-only keyboard keys but preserve local device state`() {
        val result = replacement("kime_settings",
            """{"theme":{"t":"s","v":"white"},"deployment_done":{"t":"b","v":false},"device_x":{"t":"i","v":99}}""",
            """{"height":{"t":"i","v":500},"deployment_done":{"t":"b","v":true},"device_x":{"t":"i","v":1}}""")
        assertFalse(result.has("height"))
        assertEquals("white", result.getJSONObject("theme").getString("v"))
        assertTrue(result.getJSONObject("deployment_done").getBoolean("v"))
        assertEquals(1, result.getJSONObject("device_x").getInt("v"))
    }
    @Test fun `partial preferences reset whitelisted defaults while preserving pins and unknown keys`() {
        val result = replacement("clipboard_board", """{"pins":{"t":"s","v":"remote"},"card_max_lines":{"t":"i","v":3}}""",
            """{"pins":{"t":"s","v":"local private pins"},"image_height":{"t":"i","v":150},"future_key":{"t":"b","v":true}}""")
        assertFalse(result.has("image_height"))
        assertEquals(3, result.getJSONObject("card_max_lines").getInt("v"))
        assertEquals("local private pins", result.getJSONObject("pins").getString("v"))
        assertTrue(result.getJSONObject("future_key").getBoolean("v"))
    }
    @Test fun `full portable files reset omitted defaults`() {
        assertEquals(0, replacement("caption_mode", "{}", """{"font":{"t":"i","v":26}}""").length())
    }
    @Test fun `absent portable preference files are restored to defaults transactionally`() {
        val values = mutableMapOf("kime_settings" to "{}", "caption_mode" to """{"font":{"t":"i","v":26}}""",
            "clipboard_board" to """{"pins":{"t":"s","v":"local"},"card_max_lines":{"t":"i","v":8}}""")
        val result = BackupRestoreTransaction.restore(temp.newFolder(), object : BackupPreferenceStore {
            override fun validate(json: ByteArray) { BackupManager.parsePrefs(json) }
            override fun snapshot(name: String) = (values[name] ?: "{}").toByteArray()
            override fun restore(name: String, json: ByteArray, replace: Boolean) {
                values[name] = if (replace) json.toString(Charsets.UTF_8)
                else PersonalSettingsPreferences.replacement(name, json, snapshot(name)).toString(Charsets.UTF_8)
            }
        }, PersonalSettingsPreferences.withDefaults(zip(mapOf(BackupManager.META_PREFIX + "settings.json" to "{}"))))
        assertTrue(result.isSuccess)
        assertEquals("{}", values["caption_mode"])
        val board = JSONObject(values.getValue("clipboard_board"))
        assertFalse(board.has("card_max_lines")); assertEquals("local", board.getJSONObject("pins").getString("v"))
    }
    @Test fun `a later preference write failure rolls back deletions and private pins`() {
        val values = mutableMapOf("kime_settings" to """{"height":{"t":"i","v":500}}""",
            "caption_mode" to """{"font":{"t":"i","v":26}}""", "clipboard_board" to """{"pins":{"t":"s","v":"local"}}""")
        val before = values.toMap()
        val result = BackupRestoreTransaction.restore(temp.newFolder(), object : BackupPreferenceStore {
            override fun validate(json: ByteArray) { BackupManager.parsePrefs(json) }
            override fun snapshot(name: String) = (values[name] ?: "{}").toByteArray()
            override fun restore(name: String, json: ByteArray, replace: Boolean) {
                if (!replace && name == "handwriting") error("simulated write failure")
                values[name] = if (replace) json.toString(Charsets.UTF_8)
                else PersonalSettingsPreferences.replacement(name, json, snapshot(name)).toString(Charsets.UTF_8)
            }
        }, PersonalSettingsPreferences.withDefaults(zip(mapOf(BackupManager.META_PREFIX + "settings.json" to "{}"))))
        assertTrue(result.isFailure)
        before.forEach { (key, value) -> assertEquals(value, values[key]) }
    }
}
