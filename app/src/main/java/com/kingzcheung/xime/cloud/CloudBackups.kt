package com.kingzcheung.xime.cloud

import android.content.Context
import com.kingzcheung.xime.webdav.WebDav
import com.kingzcheung.xime.webdav.WebDavBackup
import java.io.File
import java.util.UUID

object CloudBackups {
    fun configured(c: Context) = when (CloudSelection.selected(c)) {
        CloudProvider.BAIDU -> BaiduAccount.configured(c)
        CloudProvider.WEBDAV -> WebDav.isConfigured(c)
        CloudProvider.NONE -> false
    }
    fun destination(c: Context): String = when (CloudSelection.selected(c)) {
        CloudProvider.BAIDU -> "baidu:${BaiduAccount.APP_NAME}:${BaiduAccount.identity(c)}"
        CloudProvider.WEBDAV -> WebDav.config(c).let { "webdav:${it.url}\u0000${it.user}\u0000${it.folder}" }
        CloudProvider.NONE -> error("请先选择网盘")
    }
    fun upload(c: Context, name: String, bytes: ByteArray, createOnly: Boolean) {
        val client = BaiduAccount.client(c)
        val tmp = File(c.cacheDir, "baidu-backup-${UUID.randomUUID()}")
        try {
            tmp.writeBytes(bytes); client.put("backups/$name", tmp, createOnly)
            check(bytes.contentEquals(download(c, name))) { "云端备份校验失败，请重新备份" }
        } finally { tmp.delete() }
    }
    fun list(c: Context): List<WebDavBackup.Entry> = BaiduAccount.client(c).list("backups")
        .filter { !it.directory && it.name.endsWith(".zip") }.map { WebDavBackup.Entry(it.name, it.size, it.modified) }
        .sortedByDescending { it.modifiedAt }
    fun download(c: Context, name: String): ByteArray {
        require(name.none { it == '/' || it == '\\' || it.isISOControl() })
        val client = BaiduAccount.client(c)
        val e = client.list("backups").firstOrNull { it.name == name && !it.directory } ?: error("找不到云端备份")
        val max = 128 * 1024 * 1024
        require(e.size in 1..max.toLong()) { "备份超过大小限制" }
        var bytes = ByteArray(0)
        client.download(e) { bytes = it.readCloudBytes(max); require(bytes.size <= max) }
        return bytes
    }
}
