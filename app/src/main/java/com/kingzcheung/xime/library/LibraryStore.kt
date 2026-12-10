package com.kingzcheung.xime.library

import android.content.Context
import android.net.Uri
import android.provider.OpenableColumns
import android.util.AtomicFile
import kotlinx.coroutines.flow.MutableStateFlow
import org.json.JSONArray
import org.json.JSONObject
import java.io.File
import java.io.InputStream
import java.security.MessageDigest
import java.util.UUID

class LibraryStore private constructor(val context: Context) {
    private val root = File(context.noBackupFilesDir, "ReplyLibrary").apply { mkdirs() }
    val attachmentDir = File(context.getExternalFilesDir(null) ?: context.filesDir, "ReplyLibrary/attachments").apply { mkdirs() }
    private val catalog = AtomicFile(File(root, "catalog.json"))
    private val records = linkedMapOf<String, LibraryRecord>()
    private val uploaded = mutableSetOf<String>()
    private var binding = ""
    val heads = MutableStateFlow<List<LibraryRecord>>(emptyList())
    val status = MutableStateFlow("本机资料库")
    val busy = MutableStateFlow(false)
    val prefs = context.getSharedPreferences("reply_library", Context.MODE_PRIVATE)
    var loadError: String? = null; private set
    init {
        if (catalog.baseFile.exists()) try {
            val j = JSONObject(catalog.openRead().bufferedReader().use { it.readText() })
            val a = j.getJSONArray("records")
            require(a.length() <= 10000)
            for (i in 0 until a.length()) LibraryRecord.parse(a.getJSONObject(i)).let { records[it.revision] = it }
            val u = j.optJSONArray("uploaded") ?: JSONArray()
            for (i in 0 until u.length()) uploaded.add(u.getString(i))
            binding = j.optString("binding")
        } catch (_: Exception) { loadError = "本机资料索引损坏，已保留原文件；请勿清除应用数据"; status.value = loadError!! }
        publish()
    }
    private fun publish() { heads.value = LibraryRecord.heads(records.values) }
    @Synchronized private fun persist() {
        check(loadError == null) { loadError!! }
        val j = JSONObject().put("records", JSONArray(records.values.map { it.json() })).put("uploaded", JSONArray(uploaded)).put("binding", binding)
        val out = catalog.startWrite()
        try { out.write(j.toString().toByteArray()); catalog.finishWrite(out) } catch (e: Exception) { catalog.failWrite(out); throw e }
        publish()
    }
    @Synchronized fun all() = records.values.toList()
    @Synchronized fun pending() = records.values.filter { it.revision !in uploaded }
    @Synchronized fun isUploaded(r: LibraryRecord) = r.revision in uploaded
    @Synchronized fun bind(key: String) {
        check(binding.isEmpty() || binding == key) { "当前资料库已关联另一网盘。请恢复原网盘配置，避免把资料误传到其他账号。" }
        if(binding==key) return
        val before=binding
        binding = key
        try { persist() } catch(e:Exception) { binding=before;throw e }
    }
    @Synchronized fun merge(incoming: List<LibraryRecord>, acknowledged: Set<String> = emptySet()) {
        check(records.size + incoming.count { it.revision !in records } <= 10000) { "资料版本达到 10000 条，请先备份整理" }
        incoming.forEach { r ->
            r.validate()
            val previous = records[r.revision]
            check(previous == null || previous == r) { "同一资料版本的内容不一致，同步已停止" }
        }
        if(incoming.isEmpty() && acknowledged.all { it in uploaded }) return
        val before=LinkedHashMap(records);val uploadedBefore=uploaded.toSet()
        incoming.forEach { records[it.revision] = it }
        uploaded.addAll(acknowledged)
        try { persist() } catch(e:Exception) {
            records.clear();records.putAll(before);uploaded.clear();uploaded.addAll(uploadedBefore)
            throw e
        }
    }
    @Synchronized fun save(kind: String, title: String, category: String, text: String = "", old: LibraryRecord? = null, deleted: Boolean = false): LibraryRecord {
        val r = LibraryRecord(id = old?.id ?: UUID.randomUUID().toString(), parents = old?.let { listOf(it.revision) } ?: emptyList(),
            kind = kind, title = title.trim(), category = category, text = text,
            filename = old?.filename ?: "", mime = old?.mime ?: "", hash = old?.hash ?: "", bytes = old?.bytes ?: 0,
            deleted = deleted).validate()
        merge(listOf(r)); return r
    }
    fun file(r: LibraryRecord): File? = if (r.hash.isEmpty()) null else File(attachmentDir, r.hash).takeIf { it.isFile && it.length() == r.bytes }
    fun import(uri: Uri, category: String): LibraryRecord {
        require(uri.scheme == "content") { "请选择系统文件选择器中的文件" }
        val resolver = context.contentResolver
        var name = "附件"
        resolver.query(uri, arrayOf(OpenableColumns.DISPLAY_NAME, OpenableColumns.SIZE), null, null, null)?.use { c ->
            if (c.moveToFirst()) {
                name = c.getString(0).orEmpty().substringAfterLast('/').substringAfterLast('\\').take(255).ifBlank { "附件" }
                if (!c.isNull(1)) require(c.getLong(1) <= LibraryRecord.MAX_ATTACHMENT) { "单个附件最多 512 MB" }
            }
        }
        val declared = resolver.getType(uri).orEmpty().lowercase()
        val inferred=android.webkit.MimeTypeMap.getSingleton().getMimeTypeFromExtension(name.substringAfterLast('.', "").lowercase())
        val mime=if(declared.isBlank()||declared in setOf("application/octet-stream","*/*")) inferred?:"application/octet-stream" else declared
        val temp = File(attachmentDir, ".import-${UUID.randomUUID()}")
        try {
            val result = resolver.openInputStream(uri)?.use { copyChecked(it, temp) } ?: error("无法读取附件")
            val dest = File(attachmentDir, result.first)
            if (!dest.exists()) check(temp.renameTo(dest)) { "保存附件失败" }
            val kind = when { mime.startsWith("image/") -> "image"; mime.startsWith("video/") -> "video"; else -> "file" }
            val r = LibraryRecord(kind=kind, title=name.take(200), category=category, filename=name, mime=mime, hash=result.first, bytes=result.second).validate()
            merge(listOf(r)); return r
        } finally { temp.delete() }
    }
    @Synchronized fun clearDownloaded(): Int {
        val protected = records.values.filter { it.revision !in uploaded }.map { it.hash }.toSet() + offlineHashes()
        val cloud = records.values.filter { it.revision in uploaded }.map { it.hash }.toSet()
        return attachmentDir.listFiles().orEmpty().count { it.name in cloud && it.name !in protected && it.delete() }
    }
    fun offlineHashes(): Set<String> = prefs.getStringSet("offline", emptySet()).orEmpty().toSet()
    fun keepOffline(r: LibraryRecord, keep: Boolean) { prefs.edit().putStringSet("offline", offlineHashes().toMutableSet().apply { if (keep) add(r.hash) else remove(r.hash) }).apply() }
    companion object {
        @Volatile private var instance: LibraryStore? = null
        fun get(context: Context): LibraryStore = instance ?: synchronized(this) { instance ?: LibraryStore(context.applicationContext).also { instance = it } }
        fun copyChecked(input: InputStream, to: File, expectedHash: String? = null, expectedSize: Long? = null): Pair<String, Long> {
            val digest = MessageDigest.getInstance("SHA-256"); var size = 0L
            to.outputStream().use { out ->
                val buffer = ByteArray(65536)
                while (true) { val n = input.read(buffer); if (n < 0) break
                    size += n; require(size <= LibraryRecord.MAX_ATTACHMENT && (expectedSize == null || size <= expectedSize)) { "附件超过大小限制" }
                    digest.update(buffer, 0, n); out.write(buffer, 0, n)
                }
            }
            val hash = digest.digest().joinToString("") { "%02x".format(it) }
            check(size > 0 && (expectedHash == null || hash == expectedHash) && (expectedSize == null || size == expectedSize)) { "附件校验失败，请重试下载" }
            return hash to size
        }
    }
}
