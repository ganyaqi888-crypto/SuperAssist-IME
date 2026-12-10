package com.kingzcheung.xime.service

import android.os.Bundle
import android.os.ResultReceiver
import android.view.inputmethod.EditorInfo
import android.view.inputmethod.InputConnection
import android.view.inputmethod.InputContentInfo
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.withTimeoutOrNull

/** A legacy command being queued is not an acknowledgement that its content was accepted. */
internal object LibraryAttachmentProtocol {
    enum class Result { ACCEPTED, REJECTED, UNCONFIRMED }
    internal val prefixes = listOf("androidx.core.view.inputmethod", "android.support.v13.view.inputmethod")

    suspend fun commit(connection: InputConnection, editor: EditorInfo, content: InputContentInfo,
        acknowledgementMs: Long = 1_500, trace: (String) -> Unit = {}): Result {
        val flags = InputConnection.INPUT_CONTENT_GRANT_READ_URI_PERMISSION
        val mime = content.description.getMimeType(0)
        trace("native_advertised=${ImagePasteProtocol.supports(editor.contentMimeTypes, mime)}")
        // Keep native support for receivers which accept more than their advertised types.
        // ACCEPTED means the editor accepted the operation, never that a message was sent.
        val native = runCatching { connection.commitContent(content, flags, null) }
        trace("native_accepted=${native.getOrDefault(false)} error=${native.exceptionOrNull()?.javaClass?.simpleName.orEmpty()}")
        if (native.getOrDefault(false)) return Result.ACCEPTED
        for (prefix in prefixes) {
            val declared = editor.extras?.getStringArray("$prefix.EditorInfoCompat.CONTENT_MIME_TYPES")
            if (!ImagePasteProtocol.supports(declared, mime)) continue
            val base = "$prefix.InputConnectionCompat"
            val acknowledgement = CompletableDeferred<Int>()
            val receiver = object : ResultReceiver(null) {
                override fun onReceiveResult(resultCode: Int, resultData: Bundle?) { acknowledgement.complete(resultCode) }
            }
            val data = Bundle().apply {
                putParcelable("$base.CONTENT_URI", content.contentUri)
                putParcelable("$base.CONTENT_DESCRIPTION", content.description)
                putParcelable("$base.CONTENT_LINK_URI", content.linkUri)
                putInt("$base.CONTENT_FLAGS", flags)
                putParcelable("$base.CONTENT_RESULT_RECEIVER", receiver)
            }
            val queued = runCatching { connection.performPrivateCommand("$base.COMMIT_CONTENT", data) }.getOrDefault(false)
            trace("legacy=${if (prefix.startsWith("androidx")) "androidx" else "support"} queued=$queued")
            if (!queued) continue
            val ack = withTimeoutOrNull(acknowledgementMs) { acknowledgement.await() }
            trace("legacy_ack=${ack?.toString() ?: "timeout"}")
            when (ack) {
                1 -> return Result.ACCEPTED
                0 -> continue
                // Do not launch a second delivery after an ambiguous result: the first
                // receiver may still be displaying its own confirmation UI.
                else -> return Result.UNCONFIRMED
            }
        }
        return Result.REJECTED
    }
}
