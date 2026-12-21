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

class LibraryStore private constructor(val context: Context, val clipboard: Boolean = false, val space:String = "main") {
    init {require(space=="main"||LibraryRecord.uuid.matches(space))}
    val cloudRoot = if (clipboard) "ClipboardArchive-v1/main/" else "ReplyLibrary-v1/$space/"
    private val directory = if (clipboard) "ClipboardArchive" else if(space=="main") "ReplyLibrary" else "ReplyLibrary-$space"
    private val root = File(context.noBackupFilesDir, directory).apply { mkdirs() }
    val attachmentDir = File(context.getExternalFilesDir(null) ?: context.filesDir, (if(!clipboard&&space!="main")"ReplyLibrarySpaces/$space/attachments" else "$directory/attachments")).apply { mkdirs() }
    private val catalog = AtomicFile(File(root, "catalog.json"))
    private val records = linkedMapOf<String, LibraryRecord>()
    private val uploaded = mutableSetOf<String>()
    private var binding = ""
    private val expired = linkedSetOf<String>()
    private val history=linkedMapOf<String,LibraryHistorical>()
    fun objectName(r: LibraryRecord) = if(clipboard) "${r.id}-${r.hash}" else r.hash
    val heads = MutableStateFlow<List<LibraryRecord>>(emptyList())
    val status = MutableStateFlow(if (clipboard) "本机剪贴板附件" else "本机资料库")
    val busy = MutableStateFlow(false)
    val prefs = context.getSharedPreferences(if (clipboard) "clipboard_archive" else "reply_library", Context.MODE_PRIVATE)
    var loadError: String? = null; private set
    init {
        if (catalog.baseFile.exists()) try {
            val j = JSONObject(catalog.openRead().use { input -> require(input.channel.size() <= 32L*1024*1024) { "资料索引超过限制" }; input.bufferedReader().readText() })
            val a = j.getJSONArray("records")
            require(a.length() <= 100000)
            for (i in 0 until a.length()) LibraryRecord.parse(a.getJSONObject(i)).let { records[it.revision] = it }
            val u = j.optJSONArray("uploaded") ?: JSONArray()
            for (i in 0 until u.length()) uploaded.add(u.getString(i))
            binding = j.optString("binding")
            val historical=j.optJSONObject("history")?:JSONObject()
            historical.keys().forEach{revision->require(LibraryRecord.uuid.matches(revision));history[revision]=LibraryHistorical.parse(historical.getJSONObject(revision))}
            require(records.size+history.size<=100000)
            val tombstones = j.optJSONArray("expired") ?: JSONArray()
            require(tombstones.length() <= 100000)
            for(i in 0 until tombstones.length()) expired.add(tombstones.getString(i).also { require(LibraryRecord.uuid.matches(it)) })
        } catch (_: Exception) { loadError = "本机资料索引损坏，已保留原文件；请勿清除应用数据"; status.value = loadError!! }
        publish()
    }
    private fun publish() {val hidden=LibraryHistorical.hidden(records.values,history);heads.value=LibraryRecord.heads(records.values.filter{it.id !in expired&&it.revision !in hidden})}
    @Synchronized private fun persist(maxBytes:Int=24*1024*1024) {
        check(loadError == null) { loadError!! }
        var byteBudget=0L
        for(record in records.values) { byteBudget += record.json().toString().toByteArray(Charsets.UTF_8).size; check(byteBudget <= 24L*1024*1024) { "资料内容已达到本机索引容量，请导出整理后再添加" } }
        val j = JSONObject().put("records", JSONArray(records.values.map { it.json() })).put("uploaded", JSONArray(uploaded)).put("binding", binding).put("expired", JSONArray(expired))
        j.put("history",JSONObject().apply{history.forEach{(revision,h)->put(revision,h.json())}})
        val bytes=j.toString().toByteArray(Charsets.UTF_8)
        check(bytes.size<=maxBytes) { "资料索引容量已满，本次修改未保存，原资料保持完整" }
        val out = catalog.startWrite()
        try { out.write(bytes); catalog.finishWrite(out) } catch (e: Exception) { catalog.failWrite(out); throw e }
        publish()
    }
    @Synchronized fun all() = records.values.toList()
    internal val stagingDir get()=File(root,"sync-staging")
    @Synchronized internal fun graph():Map<String,LibraryHistorical> = history.toMutableMap().apply{records.values.forEach{put(it.revision,LibraryHistorical.from(it))}}
    @Synchronized fun known() = records.keys.toSet()+history.keys
    @Synchronized fun expiredIds() = expired.toSet()
    fun preserveOffline(ids: Set<String>) {
        val offline=offlineHashes()
        val keep=heads.value.filter { it.id in ids && it.hash in offline && !it.deleted }
        keep.forEach { favorite(it,preserveOffline=true) }
        if(keep.isNotEmpty()) LibrarySync.auto(get(context))
    }
    @Synchronized fun expire(ids: Set<String>) {
        check(clipboard || ids.isEmpty())
        require(ids.all { LibraryRecord.uuid.matches(it) })
        val before=expired.toSet()
        if(expired.containsAll(ids)) return
        check((expired + ids).size <= 100000) { "清理记录达到上限，已停止清理" }
        expired.addAll(ids)
        try { persist() } catch(e:Exception) { expired.clear();expired.addAll(before);throw e }
    }
    @Synchronized fun purgeExpired(id: String) {
        check(clipboard && id in expired)
        val before=LinkedHashMap(records);val oldUploaded=uploaded.toSet()
        val removed=records.values.filter { it.id == id }
        removed.forEach { records.remove(it.revision);uploaded.remove(it.revision) }
        try { persist() } catch(e:Exception) {records.clear();records.putAll(before);uploaded.clear();uploaded.addAll(oldUploaded);throw e}
        val protected=records.values.map { it.hash }.toSet()
        removed.map { it.hash }.filter { it.isNotEmpty() && it !in protected }.distinct().forEach { File(attachmentDir,it).delete() }
    }
    @Synchronized fun pending() = records.values.filter { it.revision !in uploaded && it.id !in expired }
    @Synchronized fun isUploaded(r: LibraryRecord) = r.revision in uploaded
    @Synchronized fun bind(key: String) {
        check(binding.isEmpty() || binding == key) { "当前资料库已关联另一网盘。请恢复原网盘配置，避免把资料误传到其他账号。" }
        if(binding==key) return
        val before=binding
        binding = key
        try { persist() } catch(e:Exception) { binding=before;throw e }
    }
    @Synchronized internal fun merge(incoming: List<LibraryRecord>, acknowledged: Set<String> = emptySet(), compressed:Map<String,LibraryHistorical> = emptyMap()) {
        val ordinary=acknowledged.isEmpty()&&compressed.isEmpty()&&incoming.any{!it.deleted&&it.revision !in records}
        val next=LinkedHashMap(records);val nextHistory=LinkedHashMap(history)
        compressed.forEach{(revision,h)->
            val oldRecord=next[revision];check(oldRecord==null||(oldRecord.id==h.id&&LibraryHistorical.digest(oldRecord)==h.digest)){"历史资料版本不一致"}
            val oldMetadata=nextHistory[revision];check(oldMetadata==null||(oldMetadata.id==h.id&&oldMetadata.digest==h.digest)){"历史资料摘要不一致"}
            next.remove(revision);nextHistory[revision]=h
        }
        incoming.forEach{r->r.validate();val archived=nextHistory[r.revision]
            check(archived==null||(archived.id==r.id&&archived.digest==LibraryHistorical.digest(r))){"历史资料版本不一致"}
            if(archived==null){val previous=next[r.revision];check(previous==null||previous==r){"同一资料版本的内容不一致，同步已停止"};next[r.revision]=r}
        }
        check(next.size+nextHistory.size<=100000){"资料历史达到 100000 个版本，本次写入未保存"}
        if(incoming.isEmpty()&&compressed.isEmpty()&&acknowledged.none{it in records&&it !in uploaded})return
        val before=LinkedHashMap(records);val uploadedBefore=uploaded.toSet();val historyBefore=LinkedHashMap(history)
        records.clear();records.putAll(next);history.clear();history.putAll(nextHistory);uploaded.retainAll(next.keys);uploaded.addAll(acknowledged.filter{it in next})
        try{if(!clipboard)LibraryHistorical.compact(records,history,uploaded)
            if(ordinary)check(records.size+history.size+heads.value.count{!it.deleted}<=90000){"当前资料库接近容量，请在云端与存储中归档并新建资料库；旧资料保留"}
            persist(if(ordinary)14*1024*1024 else 24*1024*1024)}
        catch(e:Exception){records.clear();records.putAll(before);uploaded.clear();uploaded.addAll(uploadedBefore);history.clear();history.putAll(historyBefore);throw e}
    }
    @Synchronized fun save(kind: String, title: String, category: String, text: String = "", old: LibraryRecord? = null, deleted: Boolean = false): LibraryRecord {
        val groups=LibraryGroups.active(heads.value)
        if(kind=="category" && !deleted) {
            require(old==null || old.text==text) { "不可修改已有分类的类型" }
            val type=LibraryGroups.scope(LibraryRecord(kind=kind,title=title,text=text))
            LibraryGroups.checkName(groups,type,title,old)
        }
        // A v1 revision may arrive before its category. Keep orphan UUIDs for later reconciliation.
        if(!deleted && category.isNotEmpty() && groups.any{it.id==category}) require(LibraryGroups.assignment(groups,kind,category,old)==category) {
            "分类已变化，请重新选择"
        }
        val r = LibraryRecord(id = old?.id ?: UUID.randomUUID().toString(), parents = old?.let { listOf(it.revision) } ?: emptyList(),
            kind = kind, title = title.trim(), category = category, text = if(deleted) "" else text,
            filename = old?.filename ?: "", mime = old?.mime ?: "", hash = old?.hash ?: "", bytes = old?.bytes ?: 0,
            deleted = deleted).validate()
        merge(listOf(r)); return r
    }
    fun file(r: LibraryRecord): File? = if (r.hash.isEmpty()) null else File(attachmentDir, r.hash).takeIf { it.isFile && it.length() == r.bytes }
    fun import(uri: Uri, category: String, allowed: () -> Boolean = { true }, deduplicate: Boolean = false): LibraryRecord {
        check(allowed()) { "已停止保存附件" }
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
            check(allowed()) { "已停止保存附件" }
            if(deduplicate) heads.value.firstOrNull { !it.deleted && it.hash == result.first && it.filename == name }?.let { existing -> commitAttachment(temp,existing,allowed); return existing }
            val kind = when { mime.startsWith("image/") -> "image"; mime.startsWith("video/") -> "video"; else -> "file" }
            val group=LibraryGroups.assignment(LibraryGroups.active(heads.value),kind,category)
            val r = LibraryRecord(kind=kind, title=name.take(200), category=group, filename=name, mime=mime, hash=result.first, bytes=result.second).validate()
            check(allowed()) { "已停止保存附件" }
            commitAttachment(temp,r,allowed); return r
        } finally { temp.delete() }
    }
    fun saveMemo(id:String,parent:String,body:String):LibraryRecord {
        require(!clipboard && LibraryRecord.uuid.matches(id) && body.isNotBlank())
        val temp=File(attachmentDir,".note-"+UUID.randomUUID())
        try {
            val (hash,size)=body.byteInputStream().use { copyChecked(it,temp) }
            heads.value.firstOrNull{it.id==id && it.hash==hash}?.let{return it}
            val r=LibraryRecord(id=id,parents=listOf(parent).filter{it.isNotBlank()},kind="file",
                title="记事本 · "+body.lineSequence().first().take(26).filterNot{it.isSurrogate()||it.isISOControl()},
                filename="记事本-$id.txt",mime="text/plain",hash=hash,bytes=size).validate()
            commitAttachment(temp,r)
            return r
        } finally {temp.delete()}
    }
    @Synchronized private fun commitAttachment(temp:File,r:LibraryRecord,allowed:()->Boolean={true}) {
        check(allowed()) { "已停止保存附件" }
        val dest=File(attachmentDir,r.hash);val created=!dest.exists()
        if(created) check(temp.renameTo(dest)) { "保存附件失败" }
        try { check(allowed()) { "已停止保存附件" };merge(listOf(r)) }
        catch(e:Exception) { if(created && records.values.none { it.hash==r.hash }) dest.delete();throw e }
    }
    /** A favorite owns an independent copy, so clipboard cleanup cannot remove it. */
    fun favorite(r: LibraryRecord, preserveOffline: Boolean = false): LibraryRecord {
        check(clipboard && !r.deleted)
        val target=get(context)
        val stable=UUID.nameUUIDFromBytes("clipboard-offline:${r.id}:${r.revision}".toByteArray(Charsets.UTF_8)).toString()
        val saved=r.copy(id=if(preserveOffline) stable else UUID.randomUUID().toString(),revision=if(preserveOffline) stable else UUID.randomUUID().toString(),parents=emptyList(),category="",time=if(preserveOffline) r.time else System.currentTimeMillis())
        if(r.hash.isNotEmpty()) {
            val source=file(r) ?: error("请先下载附件，再收藏")
            val temp=File(target.attachmentDir,".favorite-${UUID.randomUUID()}")
            try { source.inputStream().use { copyChecked(it,temp,r.hash,r.bytes) };target.commitAttachment(temp,saved) }
            finally { temp.delete() }
            if(preserveOffline) target.keepOffline(saved,true)
        } else target.merge(listOf(saved))
        return saved
    }
    @Synchronized fun clearDownloaded(): Int {
        val protected = records.values.filter { it.revision !in uploaded && it.id !in expired }.map { it.hash }.toSet() + offlineHashes()
        val cloud = records.values.filter { it.revision in uploaded }.map { it.hash }.toSet()
        return attachmentDir.listFiles().orEmpty().count { it.name in cloud && it.name !in protected && it.delete() }
    }
    /** Copies visible favorites into a separate namespace; never clears the source binding. */
    fun copyFavoritesToSpace(destination: String): LibraryStore {
        require(!clipboard && destination != space && destination != "main" && LibraryRecord.uuid.matches(destination)) { "请填写不同的新资料库编号" }
        val originals = synchronized(this) { check(loadError == null) { loadError!! }; heads.value.filter { !it.deleted }.toList() }
        check(originals.all { it.hash.isEmpty() || file(it) != null }) { "部分旧收藏附件尚未下载，请先在旧网盘下载齐全；旧库未改动" }
        val target = openSpace(context, destination)
        fun stable(value: String) = UUID.nameUUIDFromBytes("library-copy:$destination:$value".toByteArray(Charsets.UTF_8)).toString()
        val categoryIds=originals.filter { it.kind=="category" }.map { it.id }.toSet()
        val copied = originals.flatMap { original ->
            val first=original.copy(id=stable(original.id), revision=stable(original.revision), parents=emptyList())
            if(original.category in categoryIds) listOf(first,first.copy(revision=stable("category-v2:"+original.revision),parents=listOf(first.revision),category=stable(original.category))) else listOf(first)
        }
        synchronized(target) {
            check(target.loadError == null) { target.loadError!! }
            val attachments = originals.filter { it.hash.isNotEmpty() }.distinctBy { it.hash }
            val needed = attachments.filter { target.file(it) == null }.sumOf { it.bytes } + (attachments.maxOfOrNull { it.bytes } ?: 0) + 16L*1024*1024
            check(target.attachmentDir.usableSpace >= needed) { "新库复制空间不足；旧库未改动" }
            val created = mutableListOf<File>()
            try {
                for (record in attachments) {
                    com.kingzcheung.xime.cloud.SyncCancellation.check()
                    val destinationFile = File(target.attachmentDir,record.hash)
                    val existing = target.file(record)
                    val inputFile = existing ?: file(record) ?: error("旧库附件已变化，请重试")
                    val temp = File(target.attachmentDir,".migration-${UUID.randomUUID()}")
                    try {
                        inputFile.inputStream().use { copyChecked(it,temp,record.hash,record.bytes) }
                        if (existing == null) { check(temp.renameTo(destinationFile)) { "无法保存新库附件" };created.add(destinationFile) }
                    } finally { temp.delete() }
                }
                com.kingzcheung.xime.cloud.SyncCancellation.check()
                target.merge(copied)
            } catch (e: Exception) {
                created.filter { f -> target.records.values.none { it.hash == f.name } }.forEach { it.delete() }
                throw e
            }
        }
        return target
    }
    fun offlineHashes(): Set<String> = prefs.getStringSet("offline", emptySet()).orEmpty().toSet()
    fun keepOffline(r: LibraryRecord, keep: Boolean) { prefs.edit().putStringSet("offline", offlineHashes().toMutableSet().apply { if (keep) add(r.hash) else remove(r.hash) }).apply() }
    companion object {
        private val instances=mutableMapOf<String,java.lang.ref.WeakReference<LibraryStore>>()
        @Volatile private var clipboardInstance: LibraryStore? = null
        fun clipboard(context: Context): LibraryStore = clipboardInstance ?: synchronized(this) {
            clipboardInstance ?: LibraryStore(context.applicationContext, true).also { clipboardInstance = it }
        }
        fun get(context: Context): LibraryStore {
            val selected=context.getSharedPreferences("reply_library",0).getString("space","main")?:"main"
            return openSpace(context,selected)
        }
        internal fun openSpace(context:Context,selected:String):LibraryStore {
            require(selected=="main"||LibraryRecord.uuid.matches(selected))
            val key=File(context.noBackupFilesDir,if(selected=="main")"ReplyLibrary" else "ReplyLibrary-$selected").canonicalPath
            return synchronized(this){instances[key]?.get()?:LibraryStore(context.applicationContext,false,selected).also{instances[key]=java.lang.ref.WeakReference(it)}}
        }
        fun selectSpace(context:Context,space:String){require(space=="main"||LibraryRecord.uuid.matches(space));check(context.getSharedPreferences("reply_library",0).edit().putString("space",space).putBoolean("sync",false).commit())}
        fun spaces(context:Context):List<String> = listOf("main")+context.noBackupFilesDir.listFiles().orEmpty().filter{it.isDirectory&&it.name.startsWith("ReplyLibrary-")}.map{it.name.removePrefix("ReplyLibrary-")}.filter(LibraryRecord.uuid::matches)
        fun copyChecked(input: InputStream, to: File, expectedHash: String? = null, expectedSize: Long? = null): Pair<String, Long> {
            val digest = MessageDigest.getInstance("SHA-256"); var size = 0L
            to.outputStream().use { out ->
                val buffer = ByteArray(65536)
                while (true) { com.kingzcheung.xime.cloud.SyncCancellation.check(); val n = input.read(buffer); if (n < 0) break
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
