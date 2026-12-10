package com.kingzcheung.xime.settings

import org.json.JSONArray
import org.json.JSONObject
import java.security.MessageDigest
import java.util.zip.ZipInputStream

/** Content identity, independent of ZIP timestamps, object key order and export time. */
internal object PersonalSettingsFingerprint {
    fun of(bytes: ByteArray): String {
        val entries = sortedMapOf<String, ByteArray>()
        ZipInputStream(bytes.inputStream()).use { input ->
            while (true) {
                val entry = input.nextEntry ?: break
                val name = BackupManager.incomingEntry(entry.name)
                if (entry.isDirectory || name == BackupManager.CLIPBOARD_ENTRY) continue
                val content = input.readBytes()
                entries[name] = when {
                    name == BackupManager.META_PREFIX + "manifest.json" -> {
                        val root = JSONObject(content.toString(Charsets.UTF_8))
                        root.remove("createdAt")
                        canonical(root).toByteArray(Charsets.UTF_8)
                    }
                    name == BackupManager.META_PREFIX + "settings.json" ||
                        name.startsWith(BackupManager.META_PREFIX + "prefs/") ->
                        canonical(JSONObject(content.toString(Charsets.UTF_8))).toByteArray(Charsets.UTF_8)
                    else -> content
                }
            }
        }
        val digest = MessageDigest.getInstance("SHA-256")
        entries.forEach { (name, content) ->
            digest.update(name.toByteArray(Charsets.UTF_8)); digest.update(0.toByte())
            digest.update(content.size.toString().toByteArray()); digest.update(0.toByte())
            digest.update(content)
        }
        return digest.digest().joinToString("") { "%02x".format(it) }
    }

    private fun canonical(value: Any?): String = when (value) {
        is JSONObject -> value.keys().asSequence().sorted().joinToString(",", "{", "}") { key ->
            val child = value.get(key)
            // SharedPreferences StringSet ordering has no meaning.
            val encoded = if (key == "v" && value.optString("t") == "ss" && child is JSONArray)
                (0 until child.length()).map { canonical(child.get(it)) }.sorted().joinToString(",", "[", "]")
            else canonical(child)
            JSONObject.quote(key) + ":" + encoded
        }
        is JSONArray -> (0 until value.length()).joinToString(",", "[", "]") { canonical(value.get(it)) }
        is String -> JSONObject.quote(value)
        null, JSONObject.NULL -> "null"
        else -> value.toString()
    }
}
