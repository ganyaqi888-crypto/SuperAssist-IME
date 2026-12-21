package com.kingzcheung.xime.library

import android.content.Context
import android.net.ConnectivityManager
import android.net.Network
import android.net.NetworkCapabilities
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
    private val queue = kotlinx.coroutines.channels.Channel<LibraryStore>(2)
    private val pending = mutableSetOf<LibraryStore>()
    private val retries = java.util.concurrent.ConcurrentHashMap<LibraryStore, Job>()
    private val attempts = java.util.concurrent.ConcurrentHashMap<LibraryStore, Int>()
    private val networkResume = LibraryNetworkResume()
    private val networkEpoch = java.util.concurrent.atomic.AtomicInteger()
    private val tracked = java.util.concurrent.ConcurrentHashMap<LibraryStore, Boolean>()
    @Volatile private var backgroundTransfer: Deferred<Unit>? = null
    private var networkWatching = false
    @Synchronized private fun watchNetwork(context: Context) {
        if (networkWatching) return
        val manager = context.applicationContext.getSystemService(ConnectivityManager::class.java) ?: return
        try {
            if (manager.activeNetwork == null) networkResume.startOffline()
            manager.registerDefaultNetworkCallback(object : ConnectivityManager.NetworkCallback() {
                override fun onCapabilitiesChanged(network: Network, caps: NetworkCapabilities) {
                    val validated = caps.hasCapability(NetworkCapabilities.NET_CAPABILITY_INTERNET) &&
                        caps.hasCapability(NetworkCapabilities.NET_CAPABILITY_VALIDATED)
                    if (networkResume.capabilities(network.toString(), validated)) {
                        networkEpoch.incrementAndGet()
                        backgroundTransfer?.cancel(CancellationException("默认网络已切换"))
                        retries.values.forEach { it.cancel() }; retries.clear(); attempts.clear()
                        scope.launch {
                            delay(750)
                            tracked.keys.filter { current(it) && it.prefs.getBoolean("sync", false) }.forEach {
                                it.status.value = "网络已恢复，继续同步本机资料…"
                                enqueue(it)
                            }
                        }
                    }
                }
                override fun onLost(network: Network) {
                    if (networkResume.lost(network.toString())) {
                        networkEpoch.incrementAndGet()
                        backgroundTransfer?.cancel(CancellationException("默认网络已断开"))
                    }
                }
            })
            networkWatching = true
        } catch (_: SecurityException) { /* Existing periodic retries remain available. */ }
    }
    init { scope.launch {
        for(s in queue) {
            synchronized(pending) { pending.remove(s) }
            if(!s.prefs.getBoolean("sync",false)||!current(s)) continue
            val before=s.prefs.getLong("last_sync",0)
            val epoch = networkEpoch.get()
            val transfer = scope.async { sync(s) }
            backgroundTransfer = transfer
            try { transfer.await() }
            catch (cancelled: CancellationException) { currentCoroutineContext().ensureActive() }
            finally { if (backgroundTransfer === transfer) backgroundTransfer = null }
            if (epoch != networkEpoch.get()) {
                if (networkResume.ready) enqueue(s)
                continue
            }
            if(s.prefs.getLong("last_sync",0)>before) { attempts.remove(s); retries.remove(s)?.cancel() }
            else if(s.prefs.getBoolean("sync",false)) {
                val attempt=(attempts[s]?:0).coerceAtMost(6);attempts[s]=attempt+1
                retries.remove(s)?.cancel()
                retries[s]=scope.launch { delay(minOf(900_000L,15_000L*(1L shl attempt))); enqueue(s) }
            }
        }
    } }
    private fun current(s:LibraryStore)=s.clipboard||s.space==(s.prefs.getString("space","main")?:"main")
    private fun enqueue(s: LibraryStore) { if(!current(s))return;synchronized(pending) { if(pending.add(s) && queue.trySend(s).isFailure) pending.remove(s) } }
    private val http = OkHttpClient.Builder().connectTimeout(15, TimeUnit.SECONDS).readTimeout(120, TimeUnit.SECONDS)
        .writeTimeout(180, TimeUnit.SECONDS).callTimeout(10, TimeUnit.MINUTES)
        .followRedirects(false).followSslRedirects(false).build()
    fun auto(context: Context) {
        auto(LibraryStore.get(context))
    }
    fun auto(s: LibraryStore) {
        val context = s.context
        tracked.keys.removeAll { !current(it) }
        tracked[s] = true
        watchNetwork(context)
        ClipboardLan.start(s)
        if (com.kingzcheung.xime.cloud.CloudSelection.selected(context) != com.kingzcheung.xime.cloud.CloudProvider.NONE && s.prefs.getBoolean("sync", false)) enqueue(s)
    }
    private fun config(s: LibraryStore): WebDav.Config {
        com.kingzcheung.xime.cloud.CloudSelection.require(s.context, com.kingzcheung.xime.cloud.CloudProvider.WEBDAV)
        val c = WebDav.config(s.context)
        require(c.url.startsWith("https://") || (BuildConfig.DEBUG && c.url.startsWith("http://127.0.0.1:"))) { "先配置 HTTPS 坚果云 / WebDAV 地址" }
        require(c.user.isNotBlank() && c.password.isNotBlank()) { "请填写网盘账号与应用密码" }
        val key = MessageDigest.getInstance("SHA-256").digest("${c.url.trimEnd('/')}|${c.folder}|${c.user}".toByteArray()).joinToString("") { "%02x".format(it) }
        s.bind(key)
        return c.copy(folder=c.folder.trimEnd('/') + "/" + s.cloudRoot.trimEnd('/'))
    }
    private fun request(c: WebDav.Config, method: String, path: String, body: RequestBody? = null, headers: Map<String,String> = emptyMap()): Response {
        c.requireAccess()
        val b = Request.Builder().url(c.resolve(path))
            .header("Authorization", Credentials.basic(c.user, c.password, Charsets.UTF_8))
        headers.forEach { (k,v) -> b.header(k,v) }
        return com.kingzcheung.xime.cloud.SyncCancellation.execute(http.newCall(b.method(method, body).build()))
    }
    private fun checked(r: Response) { check(r.isSuccessful) { davStatusMessage(r.code) } }
    private fun readSmall(r: Response, max: Long = 256*1024): String {
        checked(r); val b = r.body; require(b.contentLength() <= max && !b.source().request(max+1)) { "云端索引超过限制" }
        return b.string()
    }
    private fun mkdir(c: WebDav.Config) {
        // Build each parent without following redirects or forwarding credentials to another host.
        var url = c.url.trimEnd('/')
        for (part in (c.folder + "/records/").split('/').filter { it.isNotBlank() }) {
            url += "/" + WebDav.encodeSegment(part)
            c.requireAccess()
            val req = Request.Builder().url("$url/").header("Authorization", Credentials.basic(c.user,c.password,Charsets.UTF_8))
                .method("MKCOL", ByteArray(0).toRequestBody(null)).build()
            com.kingzcheung.xime.cloud.SyncCancellation.execute(http.newCall(req)).use { check(it.isSuccessful || it.code==405) { davStatusMessage(it.code) } }
        }
        request(c,"MKCOL","objects/",ByteArray(0).toRequestBody(null)).use { check(it.isSuccessful || it.code==405) { davStatusMessage(it.code) } }
    }
    suspend fun sync(s: LibraryStore) = withContext(Dispatchers.IO + com.kingzcheung.xime.cloud.SyncCancellation()) {
        mutex.lock()
        s.busy.value=true
        try {
            if(s.clipboard && !ClipboardTransferPolicy.allowed(s.prefs.getBoolean("sync",false),com.kingzcheung.xime.settings.SettingsPreferences.isIncognito(s.context)||com.kingzcheung.xime.settings.IncognitoState.active,com.kingzcheung.xime.settings.IncognitoState.passwordField,com.kingzcheung.xime.settings.IncognitoState.clipboardSearch)) { s.status.value="剪贴板同步已暂停，已有本机资料保留"; return@withContext }
            if (s.clipboard && ClipboardLan.preferLocal(s)) { s.status.value="局域网直传优先，送达后显示完成"; s.prefs.edit().putLong("last_sync",System.currentTimeMillis()).apply(); return@withContext }
            check(current(s)){"资料库已切换，请重新打开当前资料库"}
            check(s.prefs.getBoolean("sync",false)) { "请先开启资料库同步" }
            if (com.kingzcheung.xime.cloud.CloudSelection.selected(s.context) == com.kingzcheung.xime.cloud.CloudProvider.BAIDU) { BaiduLibrarySync.sync(s); return@withContext }
            val c=config(s); s.status.value="正在检查云端资料…"
            val xml="""<?xml version="1.0"?><d:propfind xmlns:d="DAV:"><d:prop><d:getcontentlength/><d:resourcetype/></d:prop></d:propfind>"""
            fun listing()=request(c,"PROPFIND","records/",xml.toRequestBody("application/xml".toMediaType()),mapOf("Depth" to "1"))
            var response=listing()
            if(response.code==404) { response.close();mkdir(c);response=listing() }
            val entries=response.use { parsePropfind(readSmall(it,8L*1024*1024)) }
                .filter { !it.directory && it.name.endsWith(".json") && LibraryRecord.uuid.matches(it.name.removeSuffix(".json")) }
            require(entries.size <= 100000) { "云端资料版本过多" }
            val cleanup = if(s.clipboard) {
                val markers=request(c,"PROPFIND","expired/",xml.toRequestBody("application/xml".toMediaType()),mapOf("Depth" to "1")).use { response ->
                    if(response.code==404) emptySet() else parsePropfind(readSmall(response,8L*1024*1024)).filter { !it.directory && it.name.endsWith(".deleted") }.map { it.name.removeSuffix(".deleted") }.filter { LibraryRecord.uuid.matches(it) }.toSet()
                }
                ClipboardArchiveCleanup(s,markers, { id ->
                    request(c,"MKCOL","expired/",ByteArray(0).toRequestBody(null)).use { check(it.isSuccessful || it.code==405) { davStatusMessage(it.code) } }
                    request(c,"PUT","expired/$id.deleted","1".toRequestBody("text/plain".toMediaType())).use(::checkedResponse)
                }, { path -> request(c,"DELETE",path).use { if(it.code!=404) checked(it) } })
            } else null
            val known=s.known();val staging=LibraryRemoteImport(s.stagingDir)
            for(e in entries.filter{it.name.removeSuffix(".json") !in known}) {
                val r=staging.cached(e.name.removeSuffix(".json"))?:request(c,"GET","records/${e.name}").use{LibraryRecord.parse(JSONObject(readSmall(it)))}
                check(r.revision+".json"==e.name){"云端版本编号不一致"};staging.add(r)
            }
            val resolved=staging.resolve(s.graph(),!s.clipboard)
            com.kingzcheung.xime.cloud.SyncCancellation.check();s.merge(resolved.heads,entries.map{it.name.removeSuffix(".json")}.toSet(),resolved.historical);staging.clear()
            val seenHashes=mutableSetOf<String>()
            for (r in s.pending()) {
                if(r.hash.isNotEmpty() && seenHashes.add(s.objectName(r))) {
                    s.status.value="正在上传附件：${r.title}"
                    val exists=request(c,"HEAD","objects/${s.objectName(r)}").use { if(it.code==404) false else { checked(it); it.header("Content-Length")?.toLongOrNull()==r.bytes } }
                    if(!exists) {
                        val f=s.file(r) ?: error("附件本地副本缺失：${r.title}；请重新导入")
                        request(c,"PUT","objects/${s.objectName(r)}",f.asRequestBody("application/octet-stream".toMediaType())).use(::checkedResponse)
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
            cleanup?.finish()
            val offline=s.offlineHashes()
            // Automatically retain small non-video attachments; videos remain on-demand unless pinned.
            for(r in s.heads.value.filter { !it.deleted && it.hash.isNotEmpty() && s.file(it)==null &&
                (it.hash in offline || (it.kind!="video" && it.bytes<=20L*1024*1024 && s.prefs.getBoolean("auto_download",true))) }) download(s,c,r)
            syncPreviews(s,c)
            s.prefs.edit().putLong("last_sync",System.currentTimeMillis()).apply()
            val conflicts=s.heads.value.groupBy { it.id }.count { it.value.size>1 }
            s.status.value=if(conflicts>0) "已同步 · $conflicts 项同时修改，已保留各版本" else "已同步 · ${java.text.SimpleDateFormat("HH:mm",java.util.Locale.getDefault()).format(java.util.Date())}"
        } catch(e: CancellationException) { throw e } catch(e: Exception) { s.status.value="同步未完成：${e.message ?: "网络不可用"}。本机资料已保留" }
        finally { s.busy.value=false; mutex.unlock() }
    }
    private fun checkedResponse(r: Response) { checked(r) }
    private fun syncPreviews(s:LibraryStore,c:WebDav.Config) {
        val sent=s.prefs.getStringSet("preview_uploaded",emptySet()).orEmpty().toMutableSet()
        for(r in s.heads.value.filter{!it.deleted&&it.kind in setOf("image","video")}.distinctBy{it.hash}) {
            val preview=LibraryPreview.generate(s,r)
            if(preview!=null && r.hash !in sent && s.file(r)!=null) {
                request(c,"PUT","objects/${s.objectName(r)}.preview.jpg",preview.asRequestBody("image/jpeg".toMediaType())).use(::checkedResponse)
                sent.add(r.hash);s.prefs.edit().putStringSet("preview_uploaded",sent.toSet()).apply()
            } else if(preview==null) {
                val missingAt=s.prefs.getLong("preview_missing_${r.hash}",0)
                if(System.currentTimeMillis()-missingAt<3600000) continue
                request(c,"GET","objects/${s.objectName(r)}.preview.jpg").use { response ->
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
            request(c,"GET","objects/${s.objectName(r)}").use { response -> checked(response)
                response.body.byteStream().use { LibraryStore.copyChecked(it,temp,r.hash,r.bytes) }
            }
            val dest=File(s.attachmentDir,r.hash); check(temp.renameTo(dest)) { "无法保存下载的附件" }; return dest
        } finally { temp.delete() }
    }
    suspend fun fetch(s: LibraryStore,r:LibraryRecord):File = withContext(Dispatchers.IO + com.kingzcheung.xime.cloud.SyncCancellation()) {
        s.file(r) ?: mutex.withLock { try { s.busy.value=true; (if (com.kingzcheung.xime.cloud.CloudSelection.selected(s.context) == com.kingzcheung.xime.cloud.CloudProvider.BAIDU) BaiduLibrarySync.fetch(s,r) else download(s,config(s),r)).also { s.status.value="附件已下载，可离线使用" } } finally { s.busy.value=false } }
    }
}
