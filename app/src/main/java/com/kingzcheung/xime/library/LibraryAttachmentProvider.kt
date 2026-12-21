package com.kingzcheung.xime.library

import android.net.Uri
import android.database.Cursor
import android.os.Binder
import android.os.ParcelFileDescriptor
import android.util.Log
import androidx.core.content.FileProvider

/** Hash-addressed files still expose their original MIME type to receiving apps. */
class LibraryAttachmentProvider : FileProvider() {
    override fun query(uri: Uri, projection: Array<out String>?, selection: String?,
        selectionArgs: Array<out String>?, sortOrder: String?): Cursor {
        val requested = projection?.joinToString(",") { safeColumn(it) } ?: "default"
        trace(uri, "provider_query uid=${Binder.getCallingUid()} columns=$requested " +
            "data_requested=${projection?.contains("_data") == true} selection=${selection != null}")
        return try {
            requireNotNull(super.query(uri, projection, selection, selectionArgs, sortOrder)).also { cursor ->
                trace(uri, "provider_query_result rows=${cursor.count} " +
                    "columns=${cursor.columnNames.joinToString(",") { safeColumn(it) }}")
            }
        } catch (e: Exception) {
            trace(uri, "provider_query_failed kind=${e.javaClass.simpleName}")
            throw e
        }
    }

    override fun openFile(uri: Uri, mode: String): ParcelFileDescriptor? {
        val safeMode = mode.takeIf { it in setOf("r", "w", "wt", "wa", "rw", "rwt") } ?: "other"
        return try {
            super.openFile(uri,mode).also {
                trace(uri, "provider_open uid=${Binder.getCallingUid()} mode=$safeMode opened=${it != null}")
            }
        } catch(e:Exception) {
            trace(uri, "provider_open_failed kind=${e.javaClass.simpleName}")
            throw e
        }
    }

    override fun getType(uri: Uri): String? {
        return try {
            resolveType(uri).also { mime ->
                val safeMime = mime?.takeIf { it.matches(Regex("[A-Za-z0-9!#$&^_.+-]+/[A-Za-z0-9!#$&^_.+-]+")) }
                trace(uri, "provider_type uid=${Binder.getCallingUid()} mime=${safeMime ?: "unknown"}")
            }
        } catch (e: Exception) {
            trace(uri, "provider_type_failed kind=${e.javaClass.simpleName}")
            throw e
        }
    }

    private fun resolveType(uri: Uri): String? {
        LibraryDeliveryFiles.cachedMime(requireNotNull(context), uri)?.let { return it }
        val hash=uri.lastPathSegment.orEmpty()
        if(hash.matches(Regex("[a-f0-9]{64}"))) {
            val records=(LibraryStore.get(requireNotNull(context)).all() + LibraryStore.clipboard(requireNotNull(context)).all())
            records.lastOrNull { it.hash==hash && it.mime.isNotBlank() }?.let { return it.mime }
        }
        return super.getType(uri)
    }

    // Never log URI strings, display names, selection arguments, cursor values,
    // exception messages or filesystem paths. Only known metadata column names.
    private fun safeColumn(name: String): String = name.takeIf {
        it in setOf("_id", "_data", "_display_name", "_size", "mime_type", "title",
            "date_added", "date_modified", "duration", "width", "height", "relative_path")
    } ?: "other"

    private fun trace(uri: Uri, event: String) {
        val parts = uri.pathSegments
        val hash = parts.getOrNull(1)?.takeIf { parts.firstOrNull() == LibraryDeliveryFiles.URI_ROOT }
            ?: parts.lastOrNull()
        val id = hash?.takeIf { it.matches(Regex("[a-f0-9]{64}")) }?.take(8) ?: "unknown"
        Log.i("LibraryDelivery", "id=$id $event")
    }
}
