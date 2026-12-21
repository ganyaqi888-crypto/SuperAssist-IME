package com.kingzcheung.xime.settings

import android.app.Application
import androidx.test.core.app.ApplicationProvider
import androidx.test.ext.junit.runners.AndroidJUnit4
import com.kingzcheung.xime.model.*
import com.kingzcheung.xime.plugin.ValueCipher
import com.kingzcheung.xime.speech.SpeechModelCatalog
import org.junit.Assert.*
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.annotation.Config
import java.util.zip.ZipInputStream

@RunWith(AndroidJUnit4::class)
@Config(sdk = [34], application = Application::class)
class PhoneMigrationTest {
    private val app get() = ApplicationProvider.getApplicationContext<Application>()
    private fun cipher(prefix: String) = object : ValueCipher {
        override fun encrypt(plain: String) = prefix + plain
        override fun decrypt(stored: String) = stored.takeIf { it.startsWith(prefix) }?.removePrefix(prefix)
    }

    @Test fun legacyProfileClearsStaleQueueAndCannotInstallPlugins() {
        fun archive(path: String) = java.io.ByteArrayOutputStream().also { buffer ->
            java.util.zip.ZipOutputStream(buffer).use { zip ->
                zip.putNextEntry(java.util.zip.ZipEntry(BackupManager.META_PREFIX + path))
                zip.write("{}".toByteArray())
                zip.closeEntry()
            }
        }.toByteArray()
        val result = PersonalSettingsPreferences.withDefaults(archive("settings.json"))
        ZipInputStream(result.inputStream()).use { zip ->
            assertNotNull(generateSequence { zip.nextEntry }.find { it.name.endsWith("/model_restore_plan.json") })
            assertTrue(ModelRestore.decode(zip.readBytes()).isEmpty())
        }
        for (path in listOf("plugins.xml", "plugins/x/main.lua", "plugin_configs/test.json")) {
            assertTrue(runCatching { PersonalSettingsPreferences.withDefaults(archive(path)) }.isFailure)
        }
    }

    @Test fun encryptedTransferIncludesAllConnectionFieldsAndUndoUsesIndependentDomain() {
        val prefs = app.getSharedPreferences(PortableAssistant.STORE, 0)
        val values = mapOf("baseUrl" to "https://assistant.example.invalid/v1", "apiKey" to "secret-for-test-only",
            "model" to "sample-private-model", "skills_v1" to "skills-private")
        prefs.edit().clear().apply { values.forEach { (k,v) -> putString(k,"old-" + v) } }.commit()
        val payload = PortableAssistant.export(app, true, cipher("old-"), privateProfile = true)
        val key = ByteArray(16) { it.toByte() }
        val packed = ProfileVault.seal(payload, key)
        assertTrue(ProfileVault.locked(packed))
        assertFalse(ProfileVault.locked(PersonalSettingsPreferences.withDefaults(java.io.ByteArrayOutputStream().also {
            java.util.zip.ZipOutputStream(it).close()
        }.toByteArray())))
        assertTrue(values.values.none { it in packed.decodeToString() })
        assertFalse(packed.contentEquals(ProfileVault.seal(payload, key)))
        assertArrayEquals(payload, ProfileVault.open(packed, ProfileVault.parse(ProfileVault.format(key).lowercase())))
        assertTrue(runCatching { ProfileVault.open(packed, ByteArray(16)) }.isFailure)
        assertTrue(runCatching { ProfileVault.open(packed, key, local = true) }.isFailure)
        assertTrue(runCatching { ProfileVault.parse("123456") }.isFailure)
        prefs.edit().clear().putString("apiKey", "new-keep").commit()
        assertTrue(runCatching { PortableAssistant.applyOptions(app, payload, cipher("new-")) }.isFailure)
        assertEquals("new-keep", prefs.getString("apiKey", null))
        PortableAssistant.applyOptions(app, ProfileVault.open(packed, key), cipher("new-"), privateProfile = true)
        values.forEach { (k,v) -> assertEquals("new-" + v, prefs.getString(k,null)) }
    }

    @Test fun tamperingInvalidatesPrivateProfileBeforeAnyRestore() {
        val key = ByteArray(16) { (it+10).toByte() }
        val profile = ProfileVault.seal("personal-settings".toByteArray(), key)
        val forged = java.io.ByteArrayOutputStream()
        ZipInputStream(profile.inputStream()).use { input ->
            val entry = input.nextEntry
            val data = input.readBytes()
            data[12] = (data[12].toInt() xor 1).toByte()
            java.util.zip.ZipOutputStream(forged).use { output ->
                output.putNextEntry(java.util.zip.ZipEntry(entry.name))
                output.write(data)
                output.closeEntry()
            }
        }
        assertTrue(runCatching { ProfileVault.open(forged.toByteArray(), key) }.isFailure)
    }

    @Test fun privateCloudDigestTracksKeysWithoutDependingOnRandomIv() {
        val raw = PersonalSettingsBackup.archive(app, includePersonal = false)
        val key = ByteArray(16)
        val digest = ProfileVault.fingerprint(raw, key)
        assertEquals(digest, ProfileVault.fingerprint(ProfileVault.open(ProfileVault.seal(raw,key),key),key))
        assertNotEquals(digest, ProfileVault.fingerprint(raw, ByteArray(16){1}))
        assertNotEquals(digest, ProfileVault.fingerprint(raw, null))
    }

    @Test fun onlyCatalogIdentifiersAndVersionsTravel() {
        val inventory = mapOf(SpeechModelCatalog.PARAFORMER to "1", SpeechModelCatalog.SENSEVOICE to "2")
        assertEquals(inventory, ModelRestore.decode(ModelRestore.encode(inventory)))
        assertTrue(BuiltinModelCatalog.models.all { ModelRestore.decode(ModelRestore.encode(mapOf(it.id to "1"))).containsKey(it.id) })
        val forged = """{"../data":{"t":"s","v":"https://example.org/model"}}"""
        assertTrue(runCatching { ModelRestore.decode(forged.toByteArray()) }.isFailure)
        assertTrue(runCatching { ModelRestore.decode(ByteArray(140000)) }.isFailure)
    }

    @Test fun skipInstalledPreferExactOtherwiseAvailableNeverRetired() {
        val list = listOf(ModelVersion("new"), ModelVersion("old"), ModelVersion("gone", retired = true))
        fun model(id: String) = ModelInfo(id, id, "", ModelCategory.ASR, list)
        val queue = ModelRestore.plan(mapOf("present" to "old", "exact" to "old", "fallback" to "gone",
            "missing" to "1", "retired" to "gone"), setOf("present"),
            listOf(model("present"), model("exact"), model("fallback"), model("retired").copy(versions = list.takeLast(1))))
        assertFalse(queue.any { it.id == "present" })
        assertEquals("old", queue.single { it.id == "exact" }.version?.version)
        assertEquals("new", queue.single { it.id == "fallback" }.version?.version)
        assertEquals(setOf("missing", "retired"), queue.filter { it.version == null }.map { it.id }.toSet())
    }

    @Test fun assistantOptionsReencryptedOnTargetWithoutSecretsOrImplicitPrompts() {
        val prefs = app.getSharedPreferences(PortableAssistant.STORE, 0)
        prefs.edit().putString("apiKey","src-secret").putString("model","src-abc")
            .putString("baseUrl","src-host").putString("systemPrompt","src-private").putString("skills_v1","src-skills").commit()
        val normal = PortableAssistant.export(app, false, cipher("src-"))
        val manual = PortableAssistant.export(app, true, cipher("src-"))
        assertFalse(listOf("secret","host","private","skills").any { it in normal.decodeToString() })
        assertFalse("apiKey" in manual.decodeToString())
        prefs.edit().clear().putString("apiKey","dst-keep").putString("systemPrompt","dst-local").commit()
        PortableAssistant.applyOptions(app, normal, cipher("dst-"))
        assertEquals("dst-abc", prefs.getString("model",null))
        assertEquals("dst-local", prefs.getString("systemPrompt",null))
        PortableAssistant.applyOptions(app, manual, cipher("dst-"))
        assertEquals("dst-private", prefs.getString("systemPrompt",null))
        assertEquals("dst-skills", prefs.getString("skills_v1",null))
        assertEquals("dst-keep", prefs.getString("apiKey",null))
        assertTrue(runCatching { PortableAssistant.applyOptions(app,
            """{"apiKey":{"t":"s","v":"forged"}}""".toByteArray(), cipher("dst-")) }.isFailure)
        assertEquals("dst-keep", prefs.getString("apiKey",null))
    }

    @Test fun archiveCarriesLanguageChoicesAndModelPlanWithoutFilesOrAuth() {
        app.getSharedPreferences("asr_model", 0).edit().putString("selected_model_zh","paraformer-sensevoice").commit()
        app.getSharedPreferences("kime_settings",0).edit().putString("plugin_net_auth_dummy","private-host").commit()
        app.getSharedPreferences(ModelRestore.PREFS,0).edit().putString(SpeechModelCatalog.SENSEVOICE,"v1").commit()
        val bytes = PersonalSettingsBackup.archive(app, includePersonal = false)
        val entries = mutableMapOf<String,ByteArray>()
        ZipInputStream(bytes.inputStream()).use { zip ->
            while (true) {
                val entry = zip.nextEntry ?: break
                entries[entry.name.removePrefix(BackupManager.META_PREFIX)] = zip.readBytes()
            }
        }
        assertTrue(entries.keys.none { it.endsWith(".onnx") || it.endsWith(".bin") })
        assertTrue("paraformer-sensevoice" in entries.getValue("prefs/asr_model.json").decodeToString())
        assertFalse("private-host" in entries.getValue("settings.json").decodeToString())
        assertEquals("v1", ModelRestore.decode(entries.getValue("prefs/model_restore_plan.json"))[SpeechModelCatalog.SENSEVOICE])
    }

    @Test fun neverAdoptNetworkGrantsAndKeepVoiceCorrectionsOnlyWhenSupplied() {
        val local = """{"plugin_net_auth_x":{"t":"s","v":"local"},"stt_corrections_text":{"t":"s","v":"before"}}"""
        val source = """{"plugin_net_auth_x":{"t":"s","v":"other"},"stt_corrections_text":{"t":"s","v":"after"}}"""
        fun merged(s: String) = BackupManager.parsePrefs(PersonalSettingsPreferences.replacement("kime_settings",
            s.toByteArray(), local.toByteArray()))
        assertEquals("local", merged(source)["plugin_net_auth_x"])
        assertEquals("after", merged(source)["stt_corrections_text"])
        assertEquals("before", merged("{}")["stt_corrections_text"])
    }
}
