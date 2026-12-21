package com.kingzcheung.xime.clipboard

import android.content.ContentValues
import android.content.Context
import android.net.Uri
import android.provider.MediaStore
import com.kingzcheung.xime.platform.AndroidPlatform
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import java.util.UUID

/** Explicit user action only: publish a complete image to the photo picker, never send a message. */
internal object ClipboardGalleryExport {
    suspend fun save(context: Context, image: ClipboardImage): Uri = withContext(Dispatchers.IO) {
        check(AndroidPlatform.mediaStoreDownloads) { "Saving to gallery requires Android 10 or later" }
        val cached = ClipboardImages.getInstance(context).prepare(image)
        val resolver = context.contentResolver
        val extension = android.webkit.MimeTypeMap.getSingleton().getExtensionFromMimeType(cached.mimeType) ?: "png"
        val values = ContentValues().apply {
            put(MediaStore.Images.Media.DISPLAY_NAME, "SuperAssist-${UUID.randomUUID()}.$extension")
            put(MediaStore.Images.Media.MIME_TYPE, cached.mimeType)
            put(MediaStore.Images.Media.RELATIVE_PATH, "Pictures/SuperAssist")
            put(MediaStore.Images.Media.IS_PENDING, 1)
        }
        val uri = resolver.insert(MediaStore.Images.Media.getContentUri(MediaStore.VOLUME_EXTERNAL_PRIMARY), values)
            ?: error("Cannot create image")
        try {
            resolver.openInputStream(Uri.parse(cached.uri))!!.use { input ->
                resolver.openOutputStream(uri, "w")!!.use { output -> check(input.copyTo(output) > 0) }
            }
            check(resolver.update(uri, ContentValues().apply { put(MediaStore.Images.Media.IS_PENDING, 0) }, null, null) == 1)
            uri
        } catch (failure: Throwable) {
            runCatching { resolver.delete(uri, null, null) }
            throw failure
        }
    }
}
