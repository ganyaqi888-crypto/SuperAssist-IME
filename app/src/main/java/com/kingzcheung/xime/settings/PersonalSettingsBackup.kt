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
    private const val PREFIX = "超级助手输入法个性设置-"
    private const val AUTO_PREFIX = PREFIX + "自动-"
    private val snapshotMutex = Mutex()
    internal suspend fun withSnapshotLock(action: suspend () -> Unit) = snapshotMutex.withLock { action() }
    internal fun archive(context: Context, includePersonal: Boolean = true, includePrompts: Boolean = false, privateProfile: Boolean = false): ByteArray {
        val output = ByteArrayOutputStream()
        // Avoid even reading the clipboard database for a settings-only backup.
        BackupManager.writeLocalBackup(context, output, includePersonal = includePersonal, clipboard = null, includePrompts = includePrompts, privateProfile = privateProfile)
        return output.toByteArray()
    }
    // Background snapshots never copy a live Rime user database. Complete learning
    // history stays available through the explicit manual-backup action.
    internal suspend fun snapshot(context: Context, privateProfile: Boolean = false): ByteArray =
        snapshotMutex.withLock { archive(context, includePersonal = false, privateProfile = privateProfile) }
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
    suspend fun upload(context: Context, includePrompts: Boolean = false): String = snapshotMutex.withLock {
        val device = deviceName(context)
        val name = PREFIX + SimpleDateFormat("yyyy-MM-dd-HHmmss", Locale.ROOT).format(Date()) + "-" + device + "-" + UUID.randomUUID().toString().take(8) + ".zip"
        val destination = com.kingzcheung.xime.cloud.CloudBackups.destination(context)
        val key = ProfileVault.active(context)
        val raw = archive(context, includePrompts = includePrompts, privateProfile = key != null)
        val bytes = if (key != null) ProfileVault.seal(raw, key) else raw
        check(com.kingzcheung.xime.cloud.CloudBackups.destination(context) == destination) { "网盘已切换，请重试" }
        uploadBytes(context, name, bytes, createOnly = true)
        name
    }
    internal fun uploadBytes(context: Context, name: String, bytes: ByteArray, createOnly: Boolean,
                             config: WebDav.Config = WebDav.config(context)) {
        require(name.startsWith(PREFIX) && name.endsWith(".zip") && name.none { it == '/' || it == '\\' || it.isISOControl() })
        if (com.kingzcheung.xime.cloud.CloudSelection.selected(context) == com.kingzcheung.xime.cloud.CloudProvider.BAIDU) {
            com.kingzcheung.xime.cloud.CloudBackups.upload(context, name, bytes, createOnly); return
        }
        val client = WebDavClient(config)
        val response = client.put(WebDavBackup.DIR + name, bytes, "application/zip", createOnly = createOnly)
        check(response.ok) { "设置备份上传失败（${response.status}）" }
        val verified = client.request("GET", config.resolve(WebDavBackup.DIR + name))
        check(verified.ok && bytes.contentEquals(verified.body)) { "云端备份校验失败，请重新备份" }
    }
    fun list(context:Context) = (if (com.kingzcheung.xime.cloud.CloudSelection.selected(context) == com.kingzcheung.xime.cloud.CloudProvider.BAIDU) com.kingzcheung.xime.cloud.CloudBackups.list(context) else WebDavBackup.list(context)).filter { it.name.startsWith(PREFIX) && it.name.endsWith(".zip") }
    fun download(context: Context, name: String): ByteArray = if (com.kingzcheung.xime.cloud.CloudSelection.selected(context) == com.kingzcheung.xime.cloud.CloudProvider.BAIDU) com.kingzcheung.xime.cloud.CloudBackups.download(context, name) else WebDavBackup.download(context, name, allowPrivateProfile = true)
    fun rollbackFile(context:Context) = File(context.noBackupFilesDir,"settings-before-restore.zip")
    suspend fun restore(context: Context, bytes: ByteArray, code: String = "", undo: Boolean = false): Boolean =
        snapshotMutex.withLock {
            val locked = ProfileVault.locked(bytes)
            val destination = if (locked && !undo) com.kingzcheung.xime.cloud.CloudBackups.destination(context) else null
            val key = when {
                !locked -> null
                undo -> ProfileVault.local(context)
                else -> ProfileVault.restoreKey(context, code)
            }
            val raw = if (key == null) bytes else ProfileVault.open(bytes, key, local = undo)
            BackupManager.checkDownloadedBackup(raw)
            val incoming = PersonalSettingsPreferences.withDefaults(raw)
            AutomaticSettingsBackup.beginRestore()
            try {
                val previous = archive(context, includePrompts = true, privateProfile = true)
                val target = rollbackFile(context)
                val staging = File(target.parentFile, target.name + ".tmp")
                val local = ProfileVault.local(context)
                staging.writeBytes(ProfileVault.seal(previous, local, local = true))
                check(ProfileVault.open(staging.readBytes(), local, local = true).contentEquals(previous)) { "恢复点校验失败" }
                if (destination != null) check(com.kingzcheung.xime.cloud.CloudBackups.destination(context) == destination) { "网盘已切换，请重试" }
                check(staging.renameTo(target)) { "无法保存本机恢复点，未恢复云端设置" }
                BackupManager.importBackup(context, incoming, replacePortablePreferences = true, privateProfile = locked).getOrThrow()
                if (destination != null && com.kingzcheung.xime.cloud.CloudBackups.destination(context) == destination)
                    ProfileVault.remember(context, requireNotNull(key))
                locked
            } finally {
                AutomaticSettingsBackup.endRestore(context)
            }
        }
}
