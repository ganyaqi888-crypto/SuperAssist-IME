package com.kingzcheung.xime.library

import android.net.Uri
import android.os.Binder
import android.os.ParcelFileDescriptor
import android.util.Log
import androidx.core.content.FileProvider

/** Hash-addressed files still expose their original MIME type to receiving apps. */
class LibraryAttachmentProvider : FileProvider() {
    override fun openFile(uri: Uri, mode: String): ParcelFileDescriptor? {
        val id=uri.pathSegments.takeIf { it.firstOrNull()==LibraryDeliveryFiles.URI_ROOT }?.getOrNull(1)?.take(8)
        return try {
            super.openFile(uri,mode).also { if(id!=null)Log.i("LibraryDelivery","id=$id provider_open uid=${Binder.getCallingUid()} mode=$mode opened=${it!=null}") }
        } catch(e:Exception) {
            if(id!=null)Log.w("LibraryDelivery","id=$id provider_open_failed kind=${e.javaClass.simpleName}")
            throw e
        }
    }
    override fun getType(uri: Uri): String? {
        LibraryDeliveryFiles.cachedMime(requireNotNull(context), uri)?.let { return it }
        val hash=uri.lastPathSegment.orEmpty()
        if(hash.matches(Regex("[a-f0-9]{64}"))) {
            val records=LibraryStore.get(requireNotNull(context)).all()
            records.lastOrNull { it.hash==hash && it.mime.isNotBlank() }?.let { return it.mime }
        }
        return super.getType(uri)
    }
}
