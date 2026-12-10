package com.kingzcheung.xime.library

import android.content.Context
import android.content.Intent
import android.net.Uri
import android.webkit.MimeTypeMap
import androidx.core.content.FileProvider
import java.io.File
import java.security.MessageDigest
import java.util.UUID
import java.util.Locale

/** Stable, named, app-private copies for receivers which finish reading after the IME closes. */
internal object LibraryDeliveryFiles {
    const val DIRECTORY = "ReplyLibraryDelivery"
    const val URI_ROOT = "delivery"
    private const val RETENTION_MS = 24 * 60 * 60 * 1000L
    private const val MAX_BYTES = 768L * 1024 * 1024
    private const val MAX_FILES = 32
    private val idPattern = Regex("[a-f0-9]{64}")
    private val mimePattern = Regex("[a-z0-9!#$&^_.+-]+/[a-z0-9!#$&^_.+-]+")

    class Unavailable(message: String) : Exception(message)
    data class Ready(val uri: Uri, val file: File, val mime: String)

    fun prepare(context: Context, source: File, mime: String, filename: String): Ready {
        val actualMime = mime.trim().lowercase(Locale.ROOT).takeIf { mimePattern.matches(it) } ?: "application/octet-stream"
        val extension = MimeTypeMap.getSingleton().getExtensionFromMimeType(actualMime)
        val safeName = safeFilename(filename, extension)
        // filesDir keeps pending handoffs out of Android's opportunistic cache eviction.
        // Native settings backups use a whitelist which does not include this directory.
        val cached = prepareFile(File(context.filesDir, DIRECTORY), source, safeName, actualMime,
            System.currentTimeMillis(), onExpire = { file ->
                runCatching { context.revokeUriPermission(uri(context, file), Intent.FLAG_GRANT_READ_URI_PERMISSION) }
            })
        return Ready(uri(context, cached), cached, actualMime)
    }

    private fun uri(context: Context, file: File): Uri =
        FileProvider.getUriForFile(context, "${context.packageName}.library_files", file, file.name)

    /** Export only a basename; keep a real extension and stay below Linux's UTF-8 filename limit. */
    internal fun safeFilename(name: String, inferredExtension: String?): String {
        var value = name.substringAfterLast('/').substringAfterLast('\\').filterNot { it.isISOControl() }.trim().trim('.')
        if (value.isBlank()) value = "附件"
        if (!value.contains('.') && inferredExtension?.matches(Regex("[a-zA-Z0-9]{1,16}")) == true) value += ".$inferredExtension"
        val extension = value.substringAfterLast('.', "").takeIf { it.length in 1..16 && value.contains('.') }
        val suffix = extension?.let { ".$it" }.orEmpty()
        val stem = if (suffix.isEmpty()) value else value.removeSuffix(suffix)
        val budget = 200 - suffix.toByteArray(Charsets.UTF_8).size
        val output = StringBuilder(); var used = 0
        for (point in stem.codePoints().toArray()) {
            val part = String(Character.toChars(point)); val size = part.toByteArray(Charsets.UTF_8).size
            if (used + size > budget) break
            output.append(part); used += size
        }
        return output.toString().ifBlank { "附件" } + suffix
    }

    @Synchronized internal fun prepareFile(root: File, source: File, filename: String, mime: String, now: Long,
        retentionMs: Long = RETENTION_MS, maxBytes: Long = MAX_BYTES, maxFiles: Int = MAX_FILES,
        minFreeBytes: Long = 32L * 1024 * 1024, onExpire: (File) -> Unit = {}): File {
        require(filename.isNotBlank() && filename !in setOf(".", "..", ".mime") && !filename.contains('/') && !filename.contains('\\'))
        if (!source.isFile || source.length() <= 0 || source.length() > LibraryRecord.MAX_ATTACHMENT)
            throw Unavailable("附件文件不可用，请重新下载资料")
        if (!root.isDirectory && !root.mkdirs()) throw Unavailable("无法创建附件交付缓存，请检查存储空间")
        // Only expired copies are removed. Recent URIs may still be open in a receiving application's confirmation UI.
        root.listFiles().orEmpty().filter { it.isDirectory && idPattern.matches(it.name) }.forEach { folder ->
            if (now - folder.lastModified() >= retentionMs) {
                folder.listFiles().orEmpty().filter { it.isFile && it.name != ".mime" }.forEach(onExpire)
                folder.deleteRecursively()
            }
        }
        root.listFiles().orEmpty().filter { it.isFile && it.name.startsWith(".pending-") && now - it.lastModified() >= retentionMs }
            .forEach { it.delete() }
        val identity = listOf(source.canonicalPath, source.length().toString(), source.lastModified().toString(), filename, mime).joinToString("\u0000")
        val id = MessageDigest.getInstance("SHA-256").digest(identity.toByteArray()).joinToString("") { "%02x".format(it) }
        val folder = File(root, id); val target = File(folder, filename)
        if (target.isFile && target.length() == source.length() && File(folder, ".mime").readTextOrEmpty() == mime) {
            folder.setLastModified(now); return target
        }
        val active = root.listFiles().orEmpty().filter { it.isDirectory && idPattern.matches(it.name) }
        val usedBytes = active.sumOf { directory -> directory.listFiles().orEmpty().filter { it.isFile }.sumOf { it.length() } }
        if (active.size >= maxFiles || source.length() + mime.toByteArray().size > maxBytes - usedBytes)
            throw Unavailable("附件交付缓存暂满；正在等待接收的文件会保留，请稍后再试")
        val free = root.usableSpace
        if (free > 0 && free < source.length() + minFreeBytes) throw Unavailable("手机可用空间不足，无法准备附件")
        val temporary = File(root, ".pending-${UUID.randomUUID()}")
        try {
            source.inputStream().use { input -> temporary.outputStream().use { output -> input.copyTo(output) } }
            if (temporary.length() != source.length()) throw Unavailable("附件复制未完成，请重试")
            if (!folder.isDirectory && !folder.mkdir()) throw Unavailable("无法准备附件目录")
            File(folder, ".mime").writeText(mime)
            if (!temporary.renameTo(target)) throw Unavailable("无法准备附件文件")
            folder.setLastModified(now)
            return target
        } finally { temporary.delete() }
    }

    internal fun cachedMime(context: Context, uri: Uri): String? {
        val parts = uri.pathSegments
        if (parts.size != 3 || parts[0] != URI_ROOT || !idPattern.matches(parts[1]) || parts[2] == ".mime") return null
        val folder = File(File(context.filesDir, DIRECTORY), parts[1])
        if (!File(folder, parts[2]).isFile) return null
        return File(folder, ".mime").readTextOrEmpty().takeIf { mimePattern.matches(it) }
    }
    private fun File.readTextOrEmpty() = runCatching { if (length() <= 150) readText() else "" }.getOrDefault("")
}
