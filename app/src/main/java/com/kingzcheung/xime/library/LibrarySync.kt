package com.kingzcheung.xime.library

import android.content.Context
import com.kingzcheung.xime.BuildConfig
import com.kingzcheung.xime.webdav.WebDav
import com.kingzcheung.xime.webdav.davStatusMessage
import com.kingzcheung.xime.webdav.parsePropfind
import kotlinx.coroutines.*
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import okhttp3.*
import okhttp3.MediaType.Companion.toMediaType
import okhttp3.RequestBody.Companion.asRequestBody
import okhttp3.RequestBody.Companion.toRequestBody
import org.json.JSONObject
import java.io.File
import java.security.MessageDigest
import java.util.concurrent.TimeUnit

/** Independent namespace. No clipboard writes and no background polling when the library is closed. */
object LibrarySync {
    private val mutex = Mutex()
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
    private val http = OkHttpClient.Builder().connectTimeout(15, TimeUnit.SECONDS).readTimeout(120, TimeUnit.SECONDS)
        .writeTimeout(180, TimeUnit.SECONDS).callTimeout(10, TimeUnit.MINUTES)
        .followRedirects(false).followSslRedirects(false).build()
    private const val ROOT = "ReplyLibrary-v1/main/"
    fun auto(context: Context) {
        val s = LibraryStore.get(context)
        if (s.prefs.getBoolean("sync", false) && !s.busy.value) scope.launch { sync(s) }
    }
    private fun config(s: LibraryStore): WebDav.Config {
        val c = WebDav.config(s.context)
        require(c.url.startsWith("https://") || (BuildConfig.DEBUG && c.url.startsWith("http://127.0.0.1:"))) { "先配置 HTTPS 坚果云 / WebDAV 地址" }
        require(c.user.isNotBlank() && c.password.isNotBlank()) { "请填写网盘账号与应用密码" }
        val key = MessageDigest.getInstance("SHA-256").digest("${c.url.trimEnd('/')}|${c.folder}|${c.user}".toByteArray()).joinToString("") { "%02x".format(it) }
        s.bind(key)
        return c
    }
    private fun request(c: WebDav.Config, method: String, path: String, body: RequestBody? = null, headers: Map<String,String> = emptyMap()): Response {
        val b = Request.Builder().url(c.resolve(ROOT + path))
            .header("Authorization", Credentials.basic(c.user, c.password, Charsets.UTF_8))
        headers.forEach { (k,v) -> b.header(k,v) }
        return http.newCall(b.method(method, body).build()).execute()
    }
    private fun checked(r: Response) { check(r.isSuccessful) { davStatusMessage(r.code) } }
    private fun readSmall(r: Response, max: Long = 256*1024): String {
        checked(r); val b = r.body; require(b.contentLength() <= max && !b.source().request(max+1)) { "云端索引超过限制" }
        return b.string()
    }
    private fun mkdir(c: WebDav.Config) {
        // Build each parent without following redirects or forwarding credentials to another host.
        var url = c.url.trimEnd('/')
        for (part in (c.folder + "/" + ROOT + "records/").split('/').filter { it.isNotBlank() }) {
            url += "/" + WebDav.encodeSegment(part)
            val req = Request.Builder().url("$url/").header("Authorization", Credentials.basic(c.user,c.password,Charsets.UTF_8))
                .method("MKCOL", ByteArray(0).toRequestBody(null)).build()
            http.newCall(req).execute().use { check(it.isSuccessful || it.code==405) { davStatusMessage(it.code) } }
        }
        request(c,"MKCOL","objects/",ByteArray(0).toRequestBody(null)).use { check(it.isSuccessful || it.code==405) { davStatusMessage(it.code) } }
    }
    suspend fun sync(s: LibraryStore) = withContext(Dispatchers.IO) {
        if (!mutex.tryLock()) return@withContext
        s.busy.value=true
        try {
            check(s.prefs.getBoolean("sync",false)) { "请先开启资料库同步" }
            val c=config(s); s.status.value="正在检查云端资料…"
            val xml="""<?xml version="1.0"?><d:propfind xmlns:d="DAV:"><d:prop><d:getcontentlength/><d:resourcetype/></d:prop></d:propfind>"""
            fun listing()=request(c,"PROPFIND","records/",xml.toRequestBody("application/xml".toMediaType()),mapOf("Depth" to "1"))
            var response=listing()
            if(response.code==404) { response.close();mkdir(c);response=listing() }
            val entries=response.use { parsePropfind(readSmall(it,8L*1024*1024)) }
                .filter { !it.directory && it.name.endsWith(".json") && LibraryRecord.uuid.matches(it.name.removeSuffix(".json")) }
            require(entries.size <= 10000) { "云端资料版本过多" }
            val known=s.all().map { it.revision }.toSet()
            val incoming=mutableListOf<LibraryRecord>()
            for (e in entries.filter { it.name.removeSuffix(".json") !in known }) {
                s.status.value="正在同步资料 ${incoming.size+1}…"
                val r=request(c,"GET","records/${e.name}").use { LibraryRecord.parse(JSONObject(readSmall(it))) }
                check(r.revision+".json"==e.name) { "云端版本编号不一致" }; incoming.add(r)
            }
            s.merge(incoming, incoming.map { it.revision }.toSet())
            val seenHashes=mutableSetOf<String>()
            for (r in s.pending()) {
                if(r.hash.isNotEmpty() && seenHashes.add(r.hash)) {
                    s.status.value="正在上传附件：${r.title}"
                    val exists=request(c,"HEAD","objects/${r.hash}").use { if(it.code==404) false else { checked(it); it.header("Content-Length")?.toLongOrNull()==r.bytes } }
                    if(!exists) {
                        val f=s.file(r) ?: error("附件本地副本缺失：${r.title}；请重新导入")
                        request(c,"PUT","objects/${r.hash}",f.asRequestBody("application/octet-stream".toMediaType())).use(::checkedResponse)
                    }
                }
                request(c,"PUT","records/${r.revision}.json",r.json().toString().toRequestBody("application/json".toMediaType()),mapOf("If-None-Match" to "*")).use { response ->
                    if(response.code==412) {
                        val existing=request(c,"GET","records/${r.revision}.json").use { LibraryRecord.parse(JSONObject(readSmall(it))) }
                        check(existing==r) { "云端版本冲突，已保留本机副本" }
                    } else checked(response)
                }
                s.merge(emptyList(),setOf(r.revision))
            }
            val offline=s.offlineHashes()
            // Automatically retain small non-video attachments; videos remain on-demand unless pinned.
            for(r in s.heads.value.filter { !it.deleted && it.hash.isNotEmpty() && s.file(it)==null &&
                (it.hash in offline || (it.kind!="video" && it.bytes<=20L*1024*1024 && s.prefs.getBoolean("auto_download",true))) }) download(s,c,r)
            syncPreviews(s,c)
            s.prefs.edit().putLong("last_sync",System.currentTimeMillis()).apply()
            val conflicts=s.heads.value.groupBy { it.id }.count { it.value.size>1 }
            s.status.value=if(conflicts>0) "已同步 · $conflicts 项同时修改，已保留各版本" else "已同步 · ${java.text.SimpleDateFormat("HH:mm",java.util.Locale.getDefault()).format(java.util.Date())}"
        } catch(e: Exception) { s.status.value="同步未完成：${e.message ?: "网络不可用"}。本机资料已保留" }
        finally { s.busy.value=false; mutex.unlock() }
    }
    private fun checkedResponse(r: Response) { checked(r) }
    private fun syncPreviews(s:LibraryStore,c:WebDav.Config) {
        val sent=s.prefs.getStringSet("preview_uploaded",emptySet()).orEmpty().toMutableSet()
        for(r in s.heads.value.filter{!it.deleted&&it.kind in setOf("image","video")}.distinctBy{it.hash}) {
            val preview=LibraryPreview.generate(s,r)
            if(preview!=null && r.hash !in sent && s.file(r)!=null) {
                request(c,"PUT","objects/${r.hash}.preview.jpg",preview.asRequestBody("image/jpeg".toMediaType())).use(::checkedResponse)
                sent.add(r.hash);s.prefs.edit().putStringSet("preview_uploaded",sent.toSet()).apply()
            } else if(preview==null) {
                val missingAt=s.prefs.getLong("preview_missing_${r.hash}",0)
                if(System.currentTimeMillis()-missingAt<3600000) continue
                request(c,"GET","objects/${r.hash}.preview.jpg").use { response ->
                    if(response.code==404) s.prefs.edit().putLong("preview_missing_${r.hash}",System.currentTimeMillis()).apply()
                    else { checked(response);val body=response.body
                        check(body.contentLength()<=LibraryPreview.MAX_BYTES && !body.source().request(LibraryPreview.MAX_BYTES+1)) {"云端封面超过限制"}
                        LibraryPreview.accept(s,r,body.bytes())
                    }
                }
            }
        }
    }
    private fun download(s: LibraryStore,c: WebDav.Config,r:LibraryRecord): File {
        s.file(r)?.let { return it }
        s.status.value="正在下载：${r.title}"
        val temp=File(s.attachmentDir,".download-${java.util.UUID.randomUUID()}")
        try {
            request(c,"GET","objects/${r.hash}").use { response -> checked(response)
                response.body.byteStream().use { LibraryStore.copyChecked(it,temp,r.hash,r.bytes) }
            }
            val dest=File(s.attachmentDir,r.hash); check(temp.renameTo(dest)) { "无法保存下载的附件" }; return dest
        } finally { temp.delete() }
    }
    suspend fun fetch(s: LibraryStore,r:LibraryRecord):File = withContext(Dispatchers.IO) {
        s.file(r) ?: mutex.withLock { try { s.busy.value=true; download(s,config(s),r).also { s.status.value="附件已下载，可离线使用" } } finally { s.busy.value=false } }
    }
}
