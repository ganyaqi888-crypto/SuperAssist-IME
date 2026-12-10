package com.kingzcheung.xime.settings

import android.content.Context
import android.os.Build
import com.kingzcheung.xime.webdav.WebDavBackup
import com.kingzcheung.xime.webdav.WebDav
import com.kingzcheung.xime.webdav.WebDavClient
import java.io.ByteArrayOutputStream
import java.io.File
import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale
import java.util.UUID
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock

/** Same validated native backup format, without any clipboard entries or credentials. */
object PersonalSettingsBackup {
    private const val PREFIX = "CyIME个性设置-"
    private const val AUTO_PREFIX = PREFIX + "自动-"
    private val snapshotMutex = Mutex()
    fun archive(context: Context, includePersonal: Boolean = true): ByteArray {
        val output = ByteArrayOutputStream()
        // Avoid even reading the clipboard database for a settings-only backup.
        BackupManager.writeLocalBackup(context, output, includePersonal = includePersonal, clipboard = null)
        return output.toByteArray()
    }
    // Background snapshots never copy a live Rime user database. Complete learning
    // history stays available through the explicit manual-backup action.
    internal suspend fun snapshot(context: Context): ByteArray = snapshotMutex.withLock { archive(context, includePersonal = false) }
    internal fun deviceName(context: Context): String = (android.provider.Settings.Global.getString(context.contentResolver,"device_name")
        ?: Build.MODEL).replace(Regex("[^\\p{L}\\p{N} ._-]"), "_").take(40)
    internal fun automaticName(device: String, id: String): String {
        require(id.matches(Regex("[a-fA-F0-9]{8}-[a-fA-F0-9]{4}-[a-fA-F0-9]{4}-[a-fA-F0-9]{4}-[a-fA-F0-9]{12}")))
        return AUTO_PREFIX + device.replace(Regex("[^\\p{L}\\p{N} ._-]"), "_").take(40) + "-" + id + ".zip"
    }
    fun displayName(name: String): String = if (name.startsWith(AUTO_PREFIX)) {
        // UUID is a local installation ID; it makes each phone's automatic file independent.
        "自动 · " + name.removePrefix(AUTO_PREFIX).removeSuffix(".zip").dropLast(37)
    } else {
        val label = name.removePrefix(PREFIX).removeSuffix(".zip")
        label.drop(18).substringBeforeLast('-').ifBlank { label }
    }
    suspend fun upload(context: Context): String = snapshotMutex.withLock {
        val device = deviceName(context)
        val name = PREFIX + SimpleDateFormat("yyyy-MM-dd-HHmmss", Locale.ROOT).format(Date()) + "-" + device + "-" + UUID.randomUUID().toString().take(8) + ".zip"
        val bytes = archive(context)
        uploadBytes(context, name, bytes, createOnly = true)
        name
    }
    internal fun uploadBytes(context: Context, name: String, bytes: ByteArray, createOnly: Boolean,
                             config: WebDav.Config = WebDav.config(context)) {
        require(name.startsWith(PREFIX) && name.endsWith(".zip") && name.none { it == '/' || it == '\\' || it.isISOControl() })
        val client = WebDavClient(config)
        val response = client.put(WebDavBackup.DIR + name, bytes, "application/zip", createOnly = createOnly)
        check(response.ok) { "设置备份上传失败（${response.status}）" }
        val verified = client.request("GET", config.resolve(WebDavBackup.DIR + name))
        check(verified.ok && bytes.contentEquals(verified.body)) { "云端备份校验失败，请重新备份" }
    }
    fun list(context:Context) = WebDavBackup.list(context).filter { it.name.startsWith(PREFIX) && it.name.endsWith(".zip") }
    fun rollbackFile(context:Context) = File(context.noBackupFilesDir,"settings-before-restore.zip")
    suspend fun restore(context:Context, bytes:ByteArray) = snapshotMutex.withLock {
        AutomaticSettingsBackup.beginRestore()
        try {
        BackupManager.checkDownloadedBackup(bytes)
        val previous = archive(context)
        val target = rollbackFile(context)
        val staging = File(target.parentFile,target.name+".tmp")
        staging.writeBytes(previous)
        check(staging.renameTo(target)) { "无法保存本机恢复点，未恢复云端设置" }
        // Source defaults replace target customizations within the native rollback
        // transaction; device state and non-portable clipboard data stay local.
        BackupManager.importBackup(context, PersonalSettingsPreferences.withDefaults(bytes),
            replacePortablePreferences = true).getOrThrow()
        } finally {
            AutomaticSettingsBackup.endRestore(context)
        }
    }
}
