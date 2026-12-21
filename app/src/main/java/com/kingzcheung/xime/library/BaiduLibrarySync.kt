package com.kingzcheung.xime.library

import com.kingzcheung.xime.cloud.readCloudBytes
import com.kingzcheung.xime.cloud.BaiduAccount
import com.kingzcheung.xime.cloud.BaiduCloudClient
import org.json.JSONObject
import java.io.File
import java.util.UUID

/** Caller holds LibrarySync's mutex. Baidu acknowledgments never mark WebDAV revisions uploaded. */
internal object BaiduLibrarySync {
    fun sync(s: LibraryStore) {
        val ROOT = s.cloudRoot
        val identity=BaiduAccount.identity(s.context)
        val c = BaiduAccount.client(s.context,identity)
        s.bind("baidu:" + identity)
        val cleanup = if(s.clipboard) {
            val markers=c.list(ROOT+"expired").filter { !it.directory && it.name.endsWith(".deleted") }.map { it.name.removeSuffix(".deleted") }.filter { LibraryRecord.uuid.matches(it) }.toSet()
            ClipboardArchiveCleanup(s,markers,{id ->
                val tmp=File(s.context.cacheDir,"expiry-${UUID.randomUUID()}")
                try {tmp.writeText("1");c.put(ROOT+"expired/$id.deleted",tmp)} finally {tmp.delete()}
            },{path -> c.deleteClipboardFile(ROOT+path)})
        } else null
        s.status.value = "正在检查百度网盘…"
        val remote = c.list(ROOT + "records").filter { !it.directory && it.name.endsWith(".json") && LibraryRecord.uuid.matches(it.name.removeSuffix(".json")) }
        require(remote.size <= 100000) { "云端资料版本过多" }
        val known=s.known();val staging=LibraryRemoteImport(s.stagingDir)
        for(e in remote.filter{it.name.removeSuffix(".json") !in known}) {
            val r=staging.cached(e.name.removeSuffix(".json"))?:LibraryRecord.parse(JSONObject(read(c,e,256*1024)))
            check(r.revision+".json"==e.name){"云端版本编号不一致"};staging.add(r)
        }
        val resolved=staging.resolve(s.graph(),!s.clipboard)
        com.kingzcheung.xime.cloud.SyncCancellation.check();s.merge(resolved.heads,remote.map{it.name.removeSuffix(".json")}.toSet(),resolved.historical);staging.clear()
        val remoteIds = remote.map { it.name.removeSuffix(".json") }.toSet()
        val objects = c.list(ROOT + "objects").associateBy { it.name }.toMutableMap()
        var missing = 0
        for (r in s.all().filter { it.revision !in remoteIds && it.id !in s.expiredIds() }) {
            if (r.hash.isNotEmpty() && objects[s.objectName(r)]?.size != r.bytes) {
                val file = s.file(r)
                if (file == null) { missing++; continue }
                s.status.value = "正在上传附件：${r.title}"
                c.put(ROOT + "objects/${s.objectName(r)}", file)
                objects[s.objectName(r)] = BaiduCloudClient.Entry(s.objectName(r), "", 0, r.bytes, 0, false)
            }
            val tmp = File(s.context.cacheDir, "baidu-record-${UUID.randomUUID()}")
            try { tmp.writeText(r.json().toString()); c.put(ROOT + "records/${r.revision}.json", tmp, createOnly = true) }
            finally { tmp.delete() }
            s.merge(emptyList(),setOf(r.revision))
        }
        cleanup?.finish()
        val offline = s.offlineHashes()
        for (r in s.heads.value.filter { !it.deleted && it.hash.isNotEmpty() && s.file(it) == null &&
            (it.hash in offline || (it.kind != "video" && it.bytes <= 20L * 1024 * 1024 && s.prefs.getBoolean("auto_download", true))) }) {
            objects[s.objectName(r)]?.let { download(s, c, r, it) }
        }
        for (r in s.heads.value.filter { !it.deleted && it.kind in setOf("image", "video") }.distinctBy { it.hash }) {
            val preview = LibraryPreview.generate(s, r)
            val name = "${s.objectName(r)}.preview.jpg"
            if (preview != null && name !in objects && s.file(r) != null) c.put(ROOT + "objects/$name", preview)
            else if (preview == null) objects[name]?.let { e ->
                require(e.size <= LibraryPreview.MAX_BYTES)
                c.download(e) { input -> LibraryPreview.accept(s, r, input.readCloudBytes(LibraryPreview.MAX_BYTES.toInt())) }
            }
        }
        s.prefs.edit().putLong("last_sync", System.currentTimeMillis()).apply()
        s.status.value = if (missing > 0) "百度已同步；$missing 个旧附件缺少本机副本，未访问坚果云" else "百度网盘已同步"
    }
    private fun read(c: BaiduCloudClient, e: BaiduCloudClient.Entry, limit: Int): String {
        require(e.size in 1..limit.toLong()) { "云端索引超过限制" }
        var bytes = ByteArray(0)
        c.download(e) { bytes = it.readCloudBytes(limit); require(bytes.size <= limit) }
        return bytes.toString(Charsets.UTF_8)
    }
    private fun download(s: LibraryStore, c: BaiduCloudClient, r: LibraryRecord, e: BaiduCloudClient.Entry): File {
        s.file(r)?.let { return it }
        require(e.size == r.bytes) { "云端附件大小不匹配" }
        val temp = File(s.attachmentDir, ".download-${UUID.randomUUID()}")
        try {
            c.download(e) { LibraryStore.copyChecked(it, temp, r.hash, r.bytes) }
            return File(s.attachmentDir, r.hash).also { check(temp.renameTo(it)) { "无法保存附件" } }
        } finally { temp.delete() }
    }
    fun fetch(s: LibraryStore, r: LibraryRecord): File {
        val ROOT = s.cloudRoot
        val identity=BaiduAccount.identity(s.context)
        val c = BaiduAccount.client(s.context,identity)
        s.bind("baidu:" + identity)
        val e = c.list(ROOT + "objects").firstOrNull { it.name == s.objectName(r) && !it.directory } ?: error("百度网盘还没有这份附件；不会自动访问备用网盘")
        return download(s, c, r, e)
    }
}
