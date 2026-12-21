package com.kingzcheung.xime.service

import android.content.ClipDescription
import android.os.Bundle
import android.view.inputmethod.EditorInfo
import android.view.inputmethod.InputConnection
import android.view.inputmethod.InputContentInfo

/** Native delivery first, followed by legacy support-library protocols when advertised. */
internal object ImagePasteProtocol {
    fun advertises(editor: EditorInfo, mime: String): Boolean = supports(editor.contentMimeTypes, mime) ||
        LibraryAttachmentProtocol.prefixes.any { prefix ->
            supports(editor.extras?.getStringArray("$prefix.EditorInfoCompat.CONTENT_MIME_TYPES"), mime)
        }

    fun supports(types: Array<String>?, mime: String): Boolean = types.orEmpty().any {
        ClipDescription.compareMimeTypes(mime, it)
    }

}
