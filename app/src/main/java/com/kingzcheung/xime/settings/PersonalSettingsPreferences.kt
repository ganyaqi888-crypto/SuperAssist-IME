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
                val portableSource = JSONObject(BackupManager.stripDeviceState(source.toString()))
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
                    names += BackupManager.incomingEntry(entry.name)
                    zip.putNextEntry(ZipEntry(entry.name))
                    input.copyTo(zip); zip.closeEntry()
                }
            }
            (BackupManager.SETTINGS_PREFS + BackupManager.PARTIAL_PREFS.keys).forEach { prefs ->
                val name = BackupManager.META_PREFIX + "prefs/$prefs.json"
                if (name !in names) {
                    zip.putNextEntry(ZipEntry(name)); zip.write("{}".toByteArray()); zip.closeEntry()
                }
            }
        }
        return output.toByteArray()
    }
}
