package com.kingzcheung.xime.settings

import android.content.Context
import com.kingzcheung.xime.cloud.*
import com.kingzcheung.xime.webdav.WebDav
import com.kingzcheung.xime.webdav.WebDavClient
import org.json.JSONObject
import java.io.File

/** Names and encryption domains are independent of manual backup files. */
internal class SettingsChannel(private val context: Context, assistance: Boolean = false) {
    var stage = "连接网盘"
        private set
    private val dir = if (assistance) "assist-invites-v1/" else "settings-review-v1/"
    val destination = CloudBackups.destination(context)
    private val baidu: BaiduCloudClient? = if (CloudSelection.selected(context) == CloudProvider.BAIDU) BaiduAccount.client(context) else null
    private val dav: WebDav.Config? = if (baidu == null) WebDav.config(context) else null
    private val client: WebDavClient? = dav?.let { WebDavClient(it) }
    private val max = 20 * 1024 * 1024
    private fun ensure() { check(CloudBackups.destination(context) == destination) }
    private var listing = emptyMap<String, BaiduCloudClient.Entry>()
    fun list(): Set<String> {
        stage = "读取同步目录"
        ensure()
        return if (baidu != null) {
            listing = baidu.list(dir.trimEnd('/')).filterNot { it.directory }.associateBy { it.name }
            listing.keys
        } else requireNotNull(client).list(dir).map { it.name }.toSet()
    }
    private fun bytes(name: String): ByteArray {
        stage = "下载同步数据"
        ensure()
        if (baidu == null) {
            val result = requireNotNull(client).request("GET",requireNotNull(dav).resolve(dir + name))
            check(result.ok && result.body.size <= max)
            return result.body
        }
        val item = listing.getValue(name)
        require(item.size in 1..max.toLong())
        var result = ByteArray(0)
        baidu.download(item) { result = it.readCloudBytes(max) }
        check(result.size.toLong() == item.size)
        return result
    }
    fun get(name: String): JSONObject {
        val data = bytes(name)
        ensure()
        stage = "解密同步数据"
        val key = ProfileVault.syncKey(context, name)
        val packet = JSONObject(ProfileVault.open(data, key).decodeToString())
        require(packet.getInt("v")==1)
        stage = "核对设备设置"
        return packet
    }
    fun put(name: String, packet: JSONObject, createOnly: Boolean = false) {
        ensure()
        stage = "加密同步数据"
        val data = ProfileVault.seal(packet.put("v",1).toString().toByteArray(), ProfileVault.syncKey(context,name))
        require(data.size <= max)
        stage = "上传同步数据"
        if (baidu != null) {
            val file = File.createTempFile("settings-", ".bin", context.cacheDir)
            try { file.writeBytes(data); baidu.put(dir + name, file, createOnly) }
            finally { file.delete() }
        } else check(requireNotNull(client).put(dir + name, data, "application/octet-stream", createOnly).ok)
        list()
        val copy = bytes(name)
        stage = "验证上传结果"
        check(copy.contentEquals(data))
    }
}
