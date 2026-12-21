package com.kingzcheung.xime.library

import org.json.JSONArray
import org.json.JSONObject
import java.util.UUID

/** Immutable revisions: concurrent edits remain separate heads, never last-writer-wins. */
data class LibraryRecord(
    val revision: String = UUID.randomUUID().toString(), val id: String = UUID.randomUUID().toString(),
    val parents: List<String> = emptyList(), val kind: String, val title: String,
    val category: String = "", val text: String = "", val filename: String = "", val mime: String = "",
    val hash: String = "", val bytes: Long = 0, val deleted: Boolean = false,
    val time: Long = System.currentTimeMillis(),
) {
    fun json(): JSONObject = JSONObject().put("v", 1).put("revision", revision).put("id", id)
        .put("parents", JSONArray(parents)).put("kind", kind).put("title", title).put("category", category)
        .put("text", text).put("filename", filename).put("mime", mime).put("hash", hash).put("bytes", bytes)
        .put("deleted", deleted).put("time", time)
    fun validate(): LibraryRecord = apply {
        require(uuid.matches(revision) && uuid.matches(id) && parents.size <= 64 && parents.all { uuid.matches(it) && it != revision }) { "资料版本格式无效" }
        require(category.isEmpty() || uuid.matches(category)) { "分类编号无效" }
        require(kind in kinds && title.isNotBlank() && title.length <= 200 && text.length <= 32000 && filename.length <= 255 && mime.length <= 150) { "资料内容超过限制" }
        require(time > 0) { "资料时间无效" }
        require(bytes in 0..MAX_ATTACHMENT && (hash.isEmpty() || sha.matches(hash))) { "附件格式无效" }
        require(if (kind in setOf("text", "category")) hash.isEmpty() && bytes == 0L else hash.isNotEmpty() && bytes > 0) { "附件信息不完整" }
    }
    companion object {
        const val MAX_ATTACHMENT = 512L * 1024 * 1024
        val uuid = Regex("[a-f0-9]{8}-[a-f0-9]{4}-[a-f0-9]{4}-[a-f0-9]{4}-[a-f0-9]{12}")
        val sha = Regex("[a-f0-9]{64}")
        val kinds = setOf("text", "image", "video", "file", "category")
        fun parse(j: JSONObject): LibraryRecord {
            require(j.getInt("v") == 1) { "资料库版本不兼容" }
            val p = j.getJSONArray("parents")
            return LibraryRecord(j.getString("revision"), j.getString("id"), (0 until p.length()).map { p.getString(it) },
                j.getString("kind"), j.getString("title"), j.optString("category"), j.optString("text"),
                j.optString("filename"), j.optString("mime"), j.optString("hash"), j.optLong("bytes"),
                j.optBoolean("deleted"), j.getLong("time")).validate()
        }
        fun heads(records: Collection<LibraryRecord>): List<LibraryRecord> {
            val byRevision = records.associateBy { it.revision }
            val superseded = records.flatMap { r -> r.parents.filter { byRevision[it]?.id == r.id } }.toSet()
            return records.filter { it.revision !in superseded }.sortedWith(compareByDescending<LibraryRecord> { it.time }.thenBy { it.revision })
        }
    }
}
