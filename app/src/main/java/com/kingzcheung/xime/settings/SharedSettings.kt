package com.kingzcheung.xime.settings

import android.content.Context
import org.json.JSONArray
import org.json.JSONObject
import java.io.ByteArrayOutputStream
import java.util.Base64
import java.util.zip.ZipEntry
import java.util.zip.ZipOutputStream

/** Only transferable preferences and user configuration. No clipboard, learned text, grants or accounts. */
internal object SharedSettings {
    const val MAIN = "kime_settings"
    const val CONNECTION = "ai/connection"
    const val MODELS = "models/catalog"
    private val stores = setOf(MAIN) + BackupManager.SETTINGS_PREFS + BackupManager.PARTIAL_PREFS.keys
    private val credentials = setOf("baseUrl", "apiKey", "model")
    private val privateKeys = setOf("incognito_mode", "clipboard_sensitive_capture",
        SettingsPreferences.KEY_STT_DEBUG_RECORD, SettingsPreferences.KEY_STT_REMOTE_TYPING,
        SettingsPreferences.KEY_STT_CORRECTIONS_TEXT, "clipboard_sync_pull_interval_s", "clipboard_sync_keep_pulling")
    fun allowed(group: String, key: String): Boolean = when {
        key.isEmpty() || key.length > 400 -> false
        group == MAIN -> !SyncApplyPolicy.localOnly("$group/$key") && key !in BackupManager.DEVICE_STATE_KEYS && key !in privateKeys &&
            listOf("device_", "plugin_net_", "clipboard_sync_", "clipboard_history", "last_", "recent_",
                "incognito_", "deployment_", "stt_music_").none { key.startsWith(it) } &&
            listOf("password","api_key","token","secret").none { key.contains(it, true) }
        group in BackupManager.PARTIAL_PREFS -> key in BackupManager.PARTIAL_PREFS.getValue(group)
        group == "ai" -> key == "connection" || key !in credentials && PortableAssistant.allowed(key, true)
        else -> group in BackupManager.SETTINGS_PREFS
    }
    private fun fileAllowed(name: String): Boolean {
        if (SyncApplyPolicy.localOnly("file/$name")) return false
        if (name.any { it.isISOControl() || it == '\\' } || name.split('/').any { it in setOf("", ".", "..") }) return false
        return if (name.startsWith(BackupManager.META_PREFIX))
            name.startsWith(BackupManager.META_PREFIX+"files/") &&
                BackupManager.isFilesEntry(name.substringAfter("files/"), false)
        else BackupManager.isRimeSettingsFile(name)
    }
    private fun pref(json: JSONObject): String {
        if (json.optString("t") == "ss") {
            val a = json.getJSONArray("v")
            json.put("v", JSONArray((0 until a.length()).map { a.getString(it) }.sorted()))
        }
        return json.toString()
    }
    fun capture(c: Context): SettingsMap = buildMap {
        for (group in stores) {
            val raw = JSONObject(BackupManager.prefsToJson(c.getSharedPreferences(group, 0)))
            raw.keys().forEach { key -> if (allowed(group, key)) put("$group/$key", pref(raw.getJSONObject(key))) }
        }
        val ai = JSONObject(PortableAssistant.export(c, true, privateProfile = true).decodeToString())
        val connection = JSONObject()
        credentials.forEach { key -> if (ai.has(key)) connection.put(key, ai.getJSONObject(key)) }
        put(CONNECTION, connection.toString())
        ai.keys().forEach { key -> if (allowed("ai",key)) put("ai/$key", ai.getJSONObject(key).toString()) }
        put(MODELS, ModelRestore.capture(c).decodeToString())
        var size = 0L
        for ((name, file) in BackupManager.localBackupFiles(c.filesDir, false)) {
            if (!fileAllowed(name)) continue
            size += file.length()
            require(size <= 8L*1024*1024) { "设置文件超过同步限制" }
            put("file/$name", "b" + Base64.getEncoder().encodeToString(file.readBytes()))
        }
    }

    fun validate(patch: SettingsMap) {
        patch.forEach { (path, value) ->
            val key = path.substringAfter('/')
            val group = path.substringBefore('/')
            require('/' in path)
            when {
                group == "file" -> {
                    require(fileAllowed(key))
                    if (value.isNotEmpty()) require(value.startsWith('b') && Base64.getDecoder().decode(value.drop(1)).size <= 8*1024*1024)
                }
                path == MODELS -> ModelRestore.decode(value.toByteArray())
                path == CONNECTION -> {
                    val values = BackupManager.parsePrefs(value.toByteArray())
                    require(values.all { (k,v) -> k in credentials && v is String })
                }
                else -> {
                    require(allowed(group, key))
                    if (value.isNotEmpty()) BackupManager.parsePrefs(JSONObject().put(key,JSONObject(value)).toString().toByteArray())
                }
            }
        }
    }

    suspend fun update(c: Context, before: SettingsMap, after: SettingsMap) {
        val patch = SyncApplyPolicy.shared(SettingsMerge.diff(before, after))
        if (patch.isEmpty()) return
        validate(patch)
        val groups = patch.keys.map { it.substringBefore('/') }.distinct()
        val files = patch.filter { it.key.startsWith("file/") && it.value.isNotEmpty() }
        val saved = mutableMapOf<String,String>()
        AutomaticSettingsBackup.beginRestore()
        try {
            for (g in groups) {
                if (g == "file" || g == "models") continue
                val name = if (g == "ai") PortableAssistant.STORE else g
                val prefs = c.getSharedPreferences(name, 0)
                saved[name] = BackupManager.prefsToJson(prefs)
                if (g == "ai") {
                    val data = JSONObject(after.getValue(CONNECTION))
                    data.put("_prompts", JSONObject().put("t","b").put("v",true))
                    after.filterKeys { it.startsWith("ai/") && it != CONNECTION }.forEach { (k,v) ->
                        data.put(k.substringAfter('/'),JSONObject(v))
                    }
                    PortableAssistant.applyOptions(c, data.toString().toByteArray(), privateProfile = true)
                } else {
                    val data = JSONObject()
                    val remove = prefs.edit()
                    patch.filterKeys { it.startsWith("$g/") }.forEach { (k,v) ->
                        if (v.isEmpty()) remove.remove(k.substringAfter('/')) else data.put(k.substringAfter('/'),JSONObject(v))
                    }
                    BackupManager.restorePrefsJson(prefs, data.toString().toByteArray(), editor = remove)
                }
            }
            if (files.isNotEmpty()) {
                val out = ByteArrayOutputStream()
                ZipOutputStream(out).use { zip ->
                    files.forEach { (k,v) ->
                        zip.putNextEntry(ZipEntry(k.removePrefix("file/")))
                        zip.write(Base64.getDecoder().decode(v.drop(1)))
                        zip.closeEntry()
                    }
                }
                BackupManager.importBackup(c, out.toByteArray(), incremental = true).getOrThrow()
            }
            patch[MODELS]?.let { plan ->
                ModelRestore.adopt(c, plan.toByteArray())
                val network = c.getSystemService(android.net.ConnectivityManager::class.java)
                if (network?.isActiveNetworkMetered == false) ModelRestore.start(c)
            }
        } catch (e: Exception) {
            saved.forEach { (name,json) -> BackupManager.restorePrefsJson(c.getSharedPreferences(name,0), json.toByteArray(), true) }
            throw e
        } finally { AutomaticSettingsBackup.endRestore(c, notifySync = false) }
    }
}
