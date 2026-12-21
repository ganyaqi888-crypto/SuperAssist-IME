package com.kingzcheung.xime.service

import android.app.Application
import android.content.ClipDescription
import android.net.Uri
import android.os.Bundle
import android.os.ResultReceiver
import android.view.inputmethod.EditorInfo
import android.view.inputmethod.InputConnection
import android.view.inputmethod.InputContentInfo
import kotlinx.coroutines.test.runTest
import org.junit.Assert.*
import org.junit.Test
import org.junit.runner.RunWith
import org.mockito.kotlin.*
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config

@RunWith(RobolectricTestRunner::class)
@Config(sdk = [28], manifest = Config.NONE, application = Application::class)
class LibraryAttachmentProtocolTest {
    private val prefix = "androidx.core.view.inputmethod"
    private fun editor(vararg legacy: String) = EditorInfo().apply {
        contentMimeTypes = arrayOf("image/*", "video/*", "application/*")
        extras = Bundle().apply { legacy.forEach { putStringArray("$it.EditorInfoCompat.CONTENT_MIME_TYPES", arrayOf("application/pdf")) } }
    }
    private fun content(mime: String = "application/pdf") = InputContentInfo(Uri.parse("content://test/delivery/report.pdf"),
        ClipDescription("report.pdf", arrayOf(mime)), null)

    @Test fun `image support requires matching native or legacy MIME advertisement`() {
        val info = EditorInfo()
        assertFalse(ImagePasteProtocol.advertises(info, "image/png"))
        info.contentMimeTypes = arrayOf("text/plain")
        assertFalse(ImagePasteProtocol.advertises(info, "image/png"))
        info.contentMimeTypes = arrayOf("image/*")
        assertTrue(ImagePasteProtocol.advertises(info, "image/png"))
        info.contentMimeTypes = emptyArray()
        info.extras = Bundle().apply { putStringArray("$prefix.EditorInfoCompat.CONTENT_MIME_TYPES", arrayOf("image/jpeg")) }
        assertFalse(ImagePasteProtocol.advertises(info, "image/png"))
        assertTrue(ImagePasteProtocol.advertises(info, "image/jpeg"))
    }

    @Test fun `native acceptance preserves the actual MIME and never issues a send action`() = runTest {
        val connection = mock<InputConnection>()
        whenever(connection.commitContent(any(), any(), anyOrNull())).thenReturn(true)
        val attachment = content("video/mp4")
        assertEquals(LibraryAttachmentProtocol.Result.ACCEPTED, LibraryAttachmentProtocol.commit(connection, editor(prefix), attachment))
        verify(connection).commitContent(same(attachment), eq(InputConnection.INPUT_CONTENT_GRANT_READ_URI_PERMISSION), isNull())
        verify(connection, never()).performPrivateCommand(any(), anyOrNull())
        verify(connection, never()).performEditorAction(any())
        assertEquals("video/mp4", attachment.description.getMimeType(0))
    }

    @Test fun `legacy queued command without receiver acknowledgement remains unconfirmed`() = runTest {
        val connection = mock<InputConnection>()
        whenever(connection.performPrivateCommand(any(), anyOrNull())).thenReturn(true)
        val result = LibraryAttachmentProtocol.commit(connection, editor(prefix, "android.support.v13.view.inputmethod"), content(), acknowledgementMs = 100)
        assertEquals(LibraryAttachmentProtocol.Result.UNCONFIRMED, result)
        // A timeout must not dispatch another candidate protocol and risk duplicate delivery.
        verify(connection, times(1)).performPrivateCommand(any(), anyOrNull())
    }

    @Test fun `legacy callback is authoritative over the command queue result`() = runTest {
        val connection = mock<InputConnection>()
        whenever(connection.performPrivateCommand(any(), anyOrNull())).thenAnswer { call ->
            val data = call.getArgument<Bundle>(1)
            data.getParcelable<ResultReceiver>("$prefix.InputConnectionCompat.CONTENT_RESULT_RECEIVER")!!.send(0, null)
            true
        }
        assertEquals(LibraryAttachmentProtocol.Result.REJECTED, LibraryAttachmentProtocol.commit(connection, editor(prefix), content()))
    }

    @Test fun `legacy acknowledgement one means editor acceptance`() = runTest {
        val connection = mock<InputConnection>()
        whenever(connection.performPrivateCommand(any(), anyOrNull())).thenAnswer { call ->
            call.getArgument<Bundle>(1).getParcelable<ResultReceiver>("$prefix.InputConnectionCompat.CONTENT_RESULT_RECEIVER")!!.send(1, null)
            true
        }
        assertEquals(LibraryAttachmentProtocol.Result.ACCEPTED, LibraryAttachmentProtocol.commit(connection, editor(prefix), content()))
    }

    @Test fun `legacy MIME mismatch is not hidden by pretending a PDF is an image`() = runTest {
        val connection = mock<InputConnection>()
        val info = editor(prefix).apply { extras!!.putStringArray("$prefix.EditorInfoCompat.CONTENT_MIME_TYPES", arrayOf("image/*")) }
        assertEquals(LibraryAttachmentProtocol.Result.REJECTED, LibraryAttachmentProtocol.commit(connection, info, content()))
        verify(connection, never()).performPrivateCommand(any(), anyOrNull())
    }
}
