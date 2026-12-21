package com.kingzcheung.xime.settings

import org.json.JSONObject
import java.io.ByteArrayOutputStream
import java.util.zip.ZipEntry
import java.util.zip.ZipInputStream
import java.util.zip.ZipOutputStream

/** Explicitly adopting a profile also adopts its defaults, without touching device/clipboard state. */
internal object PersonalSettingsPreferences {
    fun replacement(name: String, incoming: ByteArray, current: ByteArray): ByteArray {
        val source = JSONObject(incoming.toString(Charsets.UTF_8))
        val local = JSONObject(current.toString(Charsets.UTF_8))
        when {
            name == "kime_settings" -> {
                val portableLocal = JSONObject(BackupManager.stripDeviceState(local.toString()))
                portableLocal.keys().asSequence().toList().forEach { local.remove(it) }
                val portableSource = JSONObject(BackupManager.stripDeviceState(source.toString(), includePersonal = true))
                portableSource.keys().forEach { local.put(it, portableSource.get(it)) }
            }
            name in BackupManager.SETTINGS_PREFS -> return incoming
            name in BackupManager.PARTIAL_PREFS -> {
                val allowed = BackupManager.PARTIAL_PREFS.getValue(name)
                allowed.forEach { local.remove(it) }
                allowed.filter { source.has(it) }.forEach { local.put(it, source.get(it)) }
            }
            else -> return incoming
        }
        return local.toString().toByteArray(Charsets.UTF_8)
    }

    /** Older snapshots omit empty preference files; synthesize them inside the same restore transaction. */
    fun withDefaults(bytes: ByteArray): ByteArray {
        val names = HashSet<String>()
        val output = ByteArrayOutputStream()
        ZipOutputStream(output).use { zip ->
            ZipInputStream(bytes.inputStream()).use { input ->
                while (true) {
                    val entry = input.nextEntry ?: break
                    if (entry.isDirectory) continue
                    val name = BackupManager.incomingEntry(entry.name)
                    val path = name.removePrefix(BackupManager.META_PREFIX)
                    require(path != "plugins.xml" && !path.startsWith("plugins/") && !path.startsWith("plugin_configs/")) {
                        "个性化备份不能安装插件或覆盖插件凭据"
                    }
                    names += name
                    zip.putNextEntry(ZipEntry(entry.name))
                    input.copyTo(zip); zip.closeEntry()
                }
            }
            (BackupManager.SETTINGS_PREFS + "clipboard_board" + ModelRestore.PREFS).forEach { prefs ->
                val name = BackupManager.META_PREFIX + "prefs/$prefs.json"
                if (name !in names) {
                    zip.putNextEntry(ZipEntry(name)); zip.write("{}".toByteArray()); zip.closeEntry()
                }
            }
        }
        return output.toByteArray()
    }
}
