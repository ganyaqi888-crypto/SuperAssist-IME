package com.kingzcheung.xime.cloud

import okhttp3.*
import okhttp3.HttpUrl.Companion.toHttpUrl
import okhttp3.MediaType.Companion.toMediaType
import okhttp3.RequestBody.Companion.toRequestBody
import org.json.JSONArray
import org.json.JSONObject
import java.io.File
import java.io.InputStream
import java.io.RandomAccessFile
import java.security.MessageDigest
import java.util.concurrent.TimeUnit

/** Official XPan APIs. No cookies, private developer secret, logging, or WebDAV fallback. */
internal class BaiduCloudClient(
    private val token: () -> String,
    appName: String,
    private val requireAccess: () -> Unit,
) {
    data class Entry(val name: String, val path: String, val id: Long, val size: Long, val modified: Long, val directory: Boolean)
    private val root = "/apps/" + appName.also { require(it.isNotBlank() && it.none { c -> c == '/' || c == '\\' || c.isISOControl() } && it !in listOf(".", "..")) }
    private val http = OkHttpClient.Builder().connectTimeout(20, TimeUnit.SECONDS).readTimeout(120, TimeUnit.SECONDS)
        .writeTimeout(180, TimeUnit.SECONDS).callTimeout(10, TimeUnit.MINUTES).followRedirects(false).followSslRedirects(false).build()
    private val folders = mutableSetOf<String>()
    private fun path(relative: String): String {
        require(!relative.startsWith('/') && relative.split('/').none { it == ".." || it == "." } && relative.none { it == '\\' || it.isISOControl() })
        return root + if (relative.isBlank()) "" else "/" + relative.trimEnd('/')
    }
    private fun url(endpoint: String, method: String, args: Map<String, String> = emptyMap()): HttpUrl {
        val b = endpoint.toHttpUrl().newBuilder().addQueryParameter("method", method).addQueryParameter("access_token", token())
        args.forEach { (k, v) -> b.addQueryParameter(k, v) }; return b.build()
    }
    private fun json(url: HttpUrl, body: RequestBody? = null, allowed: Set<Int> = setOf(0)): JSONObject {
        requireAccess()
        val r = Request.Builder().url(url).header("User-Agent", "pan.baidu.com").apply { if (body != null) post(body) }.build()
        try {
            return SyncCancellation.execute(http.newCall(r)).use { response ->
                check(response.isSuccessful) { "百度网盘请求失败（HTTP ${response.code}）" }
                val source = response.body.source()
                check(!source.request(8L * 1024 * 1024 + 1)) { "百度网盘响应过大" }
                val j = JSONObject(source.readUtf8())
                val code = j.optInt("errno", j.optInt("error_code", 0))
                check(code in allowed) { if (code in setOf(110, 111, -6)) "百度授权已失效，请重新登录" else "百度网盘返回错误 $code；本机资料已保留" }
                j
            }
        } catch (_: java.io.IOException) { error("百度网盘连接失败，请稍后重试") }
          catch (_: org.json.JSONException) { error("百度网盘响应格式异常，请稍后重试") }
    }
    private fun form(values: Map<String, String>) = FormBody.Builder().apply { values.forEach { (k,v) -> add(k,v) } }.build()
    fun list(relative: String): List<Entry> {
        val expected = path(relative)
        val out = mutableListOf<Entry>()
        for (page in 0..100) {
            val j = json(url(FILE, "list", mapOf("dir" to expected, "start" to (page * 1000).toString(), "limit" to "1000", "order" to "name")), allowed=setOf(0,-9))
            if (j.optInt("errno") == -9) return emptyList()
            var existing = expected
            while (existing.length >= root.length) {
                folders += existing
                if (existing == root) break
                existing = existing.substringBeforeLast('/')
            }
            val a = j.optJSONArray("list") ?: j.optJSONObject("data")?.optJSONArray("list") ?: error("百度网盘列表缺失")
            for (i in 0 until a.length()) {
                val e=a.getJSONObject(i); val p=e.getString("path"); val name=p.substringAfterLast('/')
                check(p.substringBeforeLast('/') == expected && name.isNotEmpty()) { "百度网盘返回了其他目录" }
                out += Entry(name,p,e.getLong("fs_id"),e.optLong("size"),e.optLong("server_mtime")*1000,e.optInt("isdir")==1)
            }
            if (a.length()<1000) return out
        }
        error("云端目录条目过多，请整理后重试")
    }
    fun mkdir(relative: String) {
        val parts=relative.trim('/').split('/').filter { it.isNotBlank() }
        for (i in 0..parts.size) {
            val p=path(parts.take(i).joinToString("/"))
            if(p in folders) continue
            json(url(FILE,"create"),form(mapOf("path" to p,"isdir" to "1","size" to "0","rtype" to "0")),setOf(0,-8))
            folders += p
        }
    }
    fun put(relative: String, file: File, createOnly: Boolean = false) {
        val p=path(relative); require(file.isFile && file.length() in 1..512L*1024*1024) { "文件为空或超过 512 MB" }
        mkdir(relative.substringBeforeLast('/', ""))
        val hashes=mutableListOf<String>(); val size=file.length()
        RandomAccessFile(file,"r").use { input ->
            while(input.filePointer<size) { val block=ByteArray(minOf(CHUNK.toLong(),size-input.filePointer).toInt());input.readFully(block);hashes+=md5(block) }
        }
        val fields=mapOf("path" to p,"size" to size.toString(),"isdir" to "0","rtype" to if(createOnly)"0" else "3","block_list" to JSONArray(hashes).toString())
        val pre=json(url(FILE,"precreate"),form(fields+mapOf("autoinit" to "1")))
        val upload=pre.getString("uploadid")
        val hostInfo=json(url("https://d.pcs.baidu.com/rest/2.0/pcs/file","locateupload",mapOf("appid" to "250528","path" to p,"uploadid" to upload,"upload_version" to "2.0")))
        val servers=hostInfo.getJSONArray("servers")
        val host=(0 until servers.length()).map { servers.getJSONObject(it).getString("server").toHttpUrl() }.firstOrNull { trusted(it) } ?: error("没有可用的百度 HTTPS 上传节点")
        val requested=pre.optJSONArray("block_list") ?: JSONArray()
        val indexes=if(requested.length()==0) listOf(0) else (0 until requested.length()).map { requested.getInt(it) }
        RandomAccessFile(file,"r").use { input -> for(index in indexes) {
            check(index in hashes.indices) { "上传分片编号异常" }
            input.seek(index.toLong()*CHUNK);val block=ByteArray(minOf(CHUNK.toLong(),size-input.filePointer).toInt());input.readFully(block)
            check(md5(block)==hashes[index]) { "文件上传期间发生改变" }
            val endpoint=host.newBuilder().encodedPath("/rest/2.0/pcs/superfile2").query(null).build().toString()
            val result=json(url(endpoint,"upload",mapOf("type" to "tmpfile","path" to p,"uploadid" to upload,"partseq" to index.toString())),
                MultipartBody.Builder().setType(MultipartBody.FORM).addFormDataPart("file","part",block.toRequestBody("application/octet-stream".toMediaType())).build())
            check(result.getString("md5").equals(hashes[index],true)) { "上传分片校验失败" }
        } }
        val created=json(url(FILE,"create"),form(fields+mapOf("uploadid" to upload)))
        check(created.getString("path")==p && created.getLong("size")==size) { "云端文件校验失败" }
    }
    /** Deliberately cannot delete library favorites, directories, or arbitrary cloud paths. */
    fun deleteClipboardFile(relative: String) {
        require(Regex("ClipboardArchive-v1/main/(records/[a-f0-9-]{36}\\.json|objects/[a-f0-9-]{36}-[a-f0-9]{64}(\\.preview\\.jpg)?)").matches(relative))
        val j=json(url(FILE,"filemanager",mapOf("opera" to "delete")),form(mapOf("async" to "0", "filelist" to JSONArray(listOf(path(relative))).toString())),setOf(0,-9))
        check(!j.has("taskid")) { "云端清理尚未确认，下次同步会继续检查" }
        val info=j.optJSONArray("info") ?: JSONArray()
        for(i in 0 until info.length()) check(info.getJSONObject(i).optInt("errno",-1) in setOf(0,-9)) { "云端附件清理未完成，下次同步重试" }
    }
    fun <T> download(entry: Entry, read: (InputStream) -> T): T {
        try { return downloadChecked(entry, read) }
        catch (_: java.io.IOException) { error("百度网盘下载中断，请稍后重试") }
        catch (_: org.json.JSONException) { error("百度网盘文件信息异常，请稍后重试") }
    }
    private fun <T> downloadChecked(entry: Entry, read: (InputStream) -> T): T {
        check(entry.path.startsWith("$root/") && !entry.directory)
        val meta=json(url("https://pan.baidu.com/rest/2.0/xpan/multimedia","filemetas",mapOf("fsids" to JSONArray(listOf(entry.id)).toString(),"dlink" to "1")))
            .getJSONArray("list").getJSONObject(0)
        check(meta.getString("path")==entry.path && meta.getLong("size")==entry.size && meta.optInt("errno")==0) { "下载文件信息不一致" }
        var link=meta.getString("dlink").toHttpUrl()
        check(trusted(link)) { "百度下载地址不受支持" }
        link=link.newBuilder().addQueryParameter("access_token",token()).build()
        repeat(6) {
            requireAccess()
            val response=SyncCancellation.execute(http.newCall(Request.Builder().url(link).header("User-Agent","pan.baidu.com").build()))
            if(response.code in 300..399) {
                val next=response.header("Location")?.let { link.resolve(it) };response.close()
                check(next!=null && trusted(next)) { "百度下载跳转地址不受支持" };link=next
            } else return response.use {
                check(it.isSuccessful) { "百度下载失败（HTTP ${it.code}）" }
                check(it.body.contentLength()<0 || it.body.contentLength()==entry.size) { "下载大小不一致" }
                it.body.byteStream().use(read)
            }
        }
        error("百度下载跳转次数过多")
    }
    companion object {
        private const val FILE="https://pan.baidu.com/rest/2.0/xpan/file"
        private const val CHUNK=4*1024*1024
        internal fun trusted(url: HttpUrl) = url.isHttps && url.username.isEmpty() && url.password.isEmpty() && url.port==443 &&
            listOf("baidu.com","baidupcs.com").any { url.host==it || url.host.endsWith(".$it") }
        private fun md5(bytes:ByteArray)=MessageDigest.getInstance("MD5").digest(bytes).joinToString(""){"%02x".format(it)}
    }
}
