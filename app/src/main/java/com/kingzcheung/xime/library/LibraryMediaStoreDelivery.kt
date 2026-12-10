package com.kingzcheung.xime.library

import android.app.job.JobInfo
import android.app.job.JobScheduler
import android.content.ComponentName
import android.content.ContentUris
import android.content.ContentValues
import android.content.Context
import android.content.Intent
import android.net.Uri
import android.os.Environment
import android.provider.MediaStore
import android.util.AtomicFile
import android.util.Log
import org.json.JSONArray
import org.json.JSONObject
import java.io.File
import java.net.URI
import java.util.Locale

/** Some OEM receivers require MediaStore's real file metadata before opening an attachment. */
internal object LibraryMediaStoreDelivery {
    private const val REGISTRY = "library-media-delivery.json"
    private const val JOB_ID = 0x4c4d5344
    data class Ready(val uri: Uri, val filesUri: Uri)
    private data class Entry(val id: String, val uri: String, val bytes: Long, val name: String,
        val mime: String, val relativePath: String, val touched: Long, val pending: Boolean, val modified: Long) {
        fun json() = JSONObject().put("id", id).put("uri", uri).put("bytes", bytes).put("name", name)
            .put("mime", mime).put("relativePath", relativePath).put("touched", touched).put("pending", pending).put("modified", modified)
    }
    private data class Metadata(val owner: String?, val name: String?, val mime: String?, val path: String?,
        val bytes: Long, val pending: Boolean, val modified: Long)

    @Synchronized fun prepare(context: Context, source: LibraryDeliveryFiles.Ready): Ready {
        val now = System.currentTimeMillis()
        val entries = read(context)
        clean(context, entries, now)
        val id = source.file.parentFile?.name.orEmpty()
        check(id.matches(Regex("[a-f0-9]{64}")))
        val old = entries.firstOrNull { it.id == id && !it.pending }
        if (old != null) {
            val metadata = query(context, Uri.parse(old.uri))
            if (metadata != null && matches(context, old, metadata) && metadata.bytes == source.file.length() &&
                metadata.modified == old.modified && !metadata.pending) {
                entries[entries.indexOf(old)] = old.copy(touched = now)
                save(context, entries)
                schedule(context)
                return ready(Uri.parse(old.uri))
            }
        }
        if (!LibraryMediaStorePolicy.hasCapacity(entries.map { it.bytes }, source.file.length()))
            throw LibraryDeliveryFiles.Unavailable("附件交付暂存已满，请稍后重试")
        if (!LibraryMediaStorePolicy.hasDiskSpace(Environment.getExternalStorageDirectory().usableSpace, source.file.length()))
            throw LibraryDeliveryFiles.Unavailable("手机可用空间不足，无法准备共享附件")
        val isVideo = source.mime.startsWith("video/")
        val collection = if (isVideo) MediaStore.Video.Media.getContentUri(MediaStore.VOLUME_EXTERNAL_PRIMARY)
            else MediaStore.Downloads.getContentUri(MediaStore.VOLUME_EXTERNAL_PRIMARY)
        val path = LibraryMediaStorePolicy.relativePath(id, isVideo)
        val values = ContentValues().apply {
            put(MediaStore.MediaColumns.DISPLAY_NAME, source.file.name)
            put(MediaStore.MediaColumns.MIME_TYPE, source.mime)
            put(MediaStore.MediaColumns.RELATIVE_PATH, path)
            put(MediaStore.MediaColumns.IS_PENDING, 1)
        }
        val uri = context.contentResolver.insert(collection, values)
            ?: throw LibraryDeliveryFiles.Unavailable("系统无法准备共享附件")
        check(LibraryMediaStorePolicy.isOwnedItemUri(uri.toString()))
        val pending = Entry(id, uri.toString(), source.file.length(), source.file.name, source.mime, path, now, true, 0)
        entries.add(pending)
        try {
            // Register before streaming, so interruption leaves only a tracked pending row.
            save(context, entries)
            context.contentResolver.openOutputStream(uri, "w")?.use { output ->
                source.file.inputStream().use { input ->
                    check(input.copyTo(output) == pending.bytes) { "Incomplete media delivery copy" }
                }
            } ?: error("MediaStore output unavailable")
            val metadata = query(context, uri) ?: error("MediaStore row unavailable")
            check(matches(context, pending, metadata))
            context.contentResolver.openFileDescriptor(uri, "r")?.use { descriptor ->
                check(descriptor.statSize == pending.bytes) { "Incomplete media delivery file" }
            } ?: error("MediaStore descriptor unavailable")
            check(context.contentResolver.update(uri, ContentValues().apply {
                put(MediaStore.MediaColumns.IS_PENDING, 0)
            }, null, null) == 1)
            val published = query(context, uri) ?: error("Published MediaStore row unavailable")
            check(matches(context, pending, published) && !published.pending)
            entries[entries.indexOf(pending)] = pending.copy(pending = false, modified = published.modified)
            save(context, entries)
            schedule(context)
            Log.i("LibraryDelivery", "id=${id.take(8)} media_staged collection=${if (isVideo) "video" else "downloads"} bytes=${pending.bytes}")
            return ready(uri)
        } catch (failure: Exception) {
            // Only the exact row just inserted here can be rolled back.
            val removed = runCatching { deleteAndConfirm(context, uri) }.getOrDefault(false)
            if (removed) entries.removeAll { it.uri == pending.uri }
            runCatching { save(context, entries) }
            schedule(context)
            throw failure
        }
    }

    private fun ready(uri: Uri) = Ready(uri,
        ContentUris.withAppendedId(MediaStore.Files.getContentUri(MediaStore.VOLUME_EXTERNAL_PRIMARY), ContentUris.parseId(uri)))

    @Synchronized fun cleanup(context: Context) {
        val entries = read(context)
        clean(context, entries, System.currentTimeMillis())
        if (entries.isEmpty()) context.getSystemService(JobScheduler::class.java)?.cancel(JOB_ID)
    }

    private fun clean(context: Context, entries: MutableList<Entry>, now: Long) {
        val iterator = entries.iterator()
        while (iterator.hasNext()) {
            val entry = iterator.next()
            if (!entry.pending && !LibraryMediaStorePolicy.isExpired(entry.touched, now)) continue
            try {
                val uri = Uri.parse(entry.uri)
                val meta = query(context, uri)
                if (meta == null) { iterator.remove(); continue }
                when (LibraryMediaStorePolicy.cleanupAction(entry.pending, meta.pending,
                    LibraryMediaStorePolicy.isExpired(entry.touched, now), matches(context, entry, meta),
                    meta.bytes == entry.bytes, meta.modified == entry.modified)) {
                    LibraryMediaStorePolicy.CleanupAction.KEEP -> continue
                    LibraryMediaStorePolicy.CleanupAction.FORGET -> { iterator.remove(); continue }
                    LibraryMediaStorePolicy.CleanupAction.DELETE -> Unit
                }
                // A zero-row delete is not proof that the provider removed the file.
                // Query failures keep the registry entry and its quota for a later retry.
                if (!deleteAndConfirm(context, uri)) continue
                val ready = ready(uri)
                listOf(ready.uri, ready.filesUri).forEach {
                    runCatching { context.revokeUriPermission(it, Intent.FLAG_GRANT_READ_URI_PERMISSION) }
                }
                iterator.remove()
            } catch (e: Exception) {
                Log.w("LibraryDelivery", "media_cleanup_deferred kind=${e.javaClass.simpleName}")
            }
        }
        save(context, entries)
    }

    private fun matches(context: Context, entry: Entry, meta: Metadata) =
        meta.owner == context.packageName && meta.name == entry.name && meta.mime == entry.mime && meta.path == entry.relativePath

    private fun deleteAndConfirm(context: Context, uri: Uri): Boolean {
        val deleted = context.contentResolver.delete(uri, null, null)
        return LibraryMediaStorePolicy.deletionConfirmed(deleted, deleted <= 0 && query(context, uri) == null)
    }

    private fun query(context: Context, uri: Uri): Metadata? {
        val columns = arrayOf(MediaStore.MediaColumns.OWNER_PACKAGE_NAME, MediaStore.MediaColumns.DISPLAY_NAME,
            MediaStore.MediaColumns.MIME_TYPE, MediaStore.MediaColumns.RELATIVE_PATH, MediaStore.MediaColumns.SIZE,
            MediaStore.MediaColumns.IS_PENDING, MediaStore.MediaColumns.DATE_MODIFIED)
        // A null cursor can mean a temporarily unavailable provider. Only an empty
        // valid cursor proves that this exact row no longer exists.
        val result = context.contentResolver.query(uri, columns, null, null, null)
            ?: error("MediaStore query unavailable")
        return result.use { cursor ->
            if (!cursor.moveToFirst()) null else Metadata(cursor.getString(0), cursor.getString(1), cursor.getString(2),
                cursor.getString(3), cursor.getLong(4), cursor.getInt(5) != 0, cursor.getLong(6))
        }
    }

    private fun registry(context: Context) = AtomicFile(File(context.noBackupFilesDir, REGISTRY))
    private fun read(context: Context): MutableList<Entry> {
        val atomic = registry(context)
        if (!atomic.baseFile.exists() && !File(atomic.baseFile.path + ".bak").exists()) return mutableListOf()
        check(atomic.baseFile.length() <= 256 * 1024) { "Invalid media registry size" }
        val json = JSONObject(atomic.openRead().bufferedReader().use { it.readText() })
        check(json.getInt("version") == 1)
        val records = json.getJSONArray("entries")
        check(records.length() <= LibraryMediaStorePolicy.MAX_FILES)
        return (0 until records.length()).map { index ->
            val row = records.getJSONObject(index)
            Entry(row.getString("id"), row.getString("uri"), row.getLong("bytes"), row.getString("name"),
                row.getString("mime"), row.getString("relativePath"), row.getLong("touched"), row.getBoolean("pending"), row.getLong("modified")).also {
                check(it.id.matches(Regex("[a-f0-9]{64}")) && LibraryMediaStorePolicy.isOwnedItemUri(it.uri))
                check(it.bytes in 1..LibraryMediaStorePolicy.MAX_BYTES && it.touched > 0)
                check(it.relativePath in setOf(LibraryMediaStorePolicy.relativePath(it.id, true), LibraryMediaStorePolicy.relativePath(it.id, false)))
                check(it.name.isNotBlank() && !it.name.contains('/') && !it.name.contains('\\'))
            }
        }.toMutableList()
    }

    private fun save(context: Context, entries: List<Entry>) {
        val atomic = registry(context)
        val stream = atomic.startWrite()
        try {
            stream.write(JSONObject().put("version", 1).put("entries", JSONArray(entries.map { it.json() })).toString().toByteArray())
            atomic.finishWrite(stream)
        } catch (e: Exception) { atomic.failWrite(stream); throw e }
    }

    private fun schedule(context: Context) {
        // Android may defer cleanup in Doze; retention is never shortened for an active receiver.
        runCatching {
            val scheduler = context.getSystemService(JobScheduler::class.java) ?: return
            if (scheduler.getPendingJob(JOB_ID) == null) scheduler.schedule(JobInfo.Builder(JOB_ID,
                ComponentName(context, LibraryMediaStoreCleanupJob::class.java))
                .setPersisted(true).setPeriodic(6 * 60 * 60 * 1000L).build())
        }.onFailure { Log.w("LibraryDelivery", "media_cleanup_schedule_failed kind=${it.javaClass.simpleName}") }
    }
}

internal object LibraryMediaStorePolicy {
    const val MAX_FILES = 32
    const val MAX_BYTES = 768L * 1024 * 1024
    const val RETENTION_MS = 24 * 60 * 60 * 1000L
    private const val MIN_FREE_BYTES = 32L * 1024 * 1024
    enum class CleanupAction { KEEP, FORGET, DELETE }

    fun cleanupAction(recordedPending: Boolean, actualPending: Boolean, expired: Boolean,
        identityMatches: Boolean, sizeMatches: Boolean, modifiedMatches: Boolean): CleanupAction {
        if (!recordedPending && !expired) return CleanupAction.KEEP
        if (!identityMatches) return CleanupAction.FORGET
        if (recordedPending) {
            // Publishing may have succeeded just before the final registry write
            // was interrupted. We have no trustworthy published modification
            // baseline: retain and count this row until the user removes it.
            return if (actualPending) CleanupAction.DELETE else CleanupAction.KEEP
        }
        if (!sizeMatches || !modifiedMatches) return CleanupAction.FORGET
        // Do not delete a row that another editor has made pending again.
        return if (actualPending) CleanupAction.KEEP else CleanupAction.DELETE
    }

    fun deletionConfirmed(deletedRows: Int, confirmedAbsent: Boolean): Boolean = deletedRows > 0 || confirmedAbsent
    fun hasDiskSpace(available: Long, incoming: Long): Boolean = incoming in 1..MAX_BYTES &&
        available >= incoming + MIN_FREE_BYTES
    fun applies(manufacturer: String, brand: String, sdk: Int, target: String, mime: String): Boolean =
        sdk >= 36 && target == "com.tencent.mm" && !mime.startsWith("image/", true) &&
            (manufacturer.lowercase(Locale.ROOT) == "xiaomi" || brand.lowercase(Locale.ROOT) in setOf("xiaomi", "redmi", "poco"))
    fun isExpired(touched: Long, now: Long): Boolean = now >= touched && now - touched >= RETENTION_MS
    fun relativePath(id: String, video: Boolean): String {
        require(id.matches(Regex("[a-f0-9]{64}")))
        return (if (video) "Movies/" else "Download/") + "SuperAssist-Delivery/$id/"
    }
    fun hasCapacity(existing: List<Long>, incoming: Long): Boolean = incoming in 1..MAX_BYTES &&
        existing.size < MAX_FILES && existing.all { it in 1..MAX_BYTES } && existing.sum() <= MAX_BYTES - incoming
    fun isOwnedItemUri(value: String): Boolean = runCatching {
        val uri = URI(value)
        uri.scheme == "content" && uri.rawAuthority == "media" && uri.rawQuery == null && uri.rawFragment == null &&
            Regex("/external_primary/(?:video/media|downloads)/[1-9][0-9]*").matches(uri.rawPath)
    }.getOrDefault(false)
}
