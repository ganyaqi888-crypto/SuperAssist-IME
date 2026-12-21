package com.kingzcheung.xime.service

import android.content.ClipDescription
import android.content.Intent
import android.util.Log
import android.view.inputmethod.InputContentInfo
import android.widget.Toast
import com.kingzcheung.xime.library.*
import com.kingzcheung.xime.platform.AndroidPlatform
import kotlinx.coroutines.launch
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext

/** Long-press delivery. Never presses Enter or performs an editor SEND action. */
internal class LibraryAttachmentDelivery(private val service:XimeInputMethodService) {
    private var busy=false
    fun deliver(record:LibraryRecord) = deliverSource {
        val store=LibraryStore.get(service)
        if(store.file(record)==null) toast("正在下载附件…")
        Triple(store.file(record) ?: LibrarySync.fetch(store,record),record.mime,record.filename)
    }
    fun deliverPdfPage(pdf:java.io.File,page:Int) = deliverSource {
        val file=kotlinx.coroutines.withContext(kotlinx.coroutines.Dispatchers.IO){LibraryPdfPages.export(service,pdf,page)}
        Triple(file,"image/png","第${page+1}页.png")
    }
    private fun deliverSource(source:suspend ()->Triple<java.io.File,String,String>) {
        if(busy)return
        val connection=service.currentInputConnection ?: return
        val editor=service.currentInputEditorInfo ?: return
        val session=service.uiState.value.inputSessionId
        busy=true
        service.serviceScope.launch {
            try {
                val (file,mime,filename)=source()
                if(service.uiState.value.inputSessionId!=session || service.currentInputConnection!==connection) {
                    toast("输入框已切换，请重新长按资料");return@launch
                }
                val prepared=withContext(Dispatchers.IO) { LibraryDeliveryFiles.prepare(service,file,mime,filename) }
                // Preparing a large file may outlive the original input session.
                if(service.uiState.value.inputSessionId!=session || service.currentInputConnection!==connection) {
                    toast("输入框已切换，请重新长按资料");return@launch
                }
                val target=editor.packageName
                val id=prepared.uri.pathSegments.getOrNull(1).orEmpty().take(8)
                fun trace(event:String) { Log.i("LibraryDelivery","id=$id $event") }
                val declared=editor.contentMimeTypes.orEmpty().joinToString(",") { it.take(150).replace(Regex("[^A-Za-z0-9/*+._-]"), "_") }
                trace("begin sdk=${AndroidPlatform.sdk} target=$target mime=${prepared.mime} bytes=${prepared.file.length()} types=$declared")
                var contentUri = prepared.uri
                var mediaFilesUri: android.net.Uri? = null
                if (LibraryMediaStorePolicy.applies(AndroidPlatform.manufacturer, AndroidPlatform.brand, AndroidPlatform.sdk, target, prepared.mime)) {
                    val staged = try {
                        withContext(Dispatchers.IO) { LibraryMediaStoreDelivery.prepare(service, prepared) }
                    } catch (failure: Exception) {
                        if (failure is kotlinx.coroutines.CancellationException) throw failure
                        trace("media_staging_failed kind=${failure.javaClass.simpleName}")
                        null
                    }
                    if(service.uiState.value.inputSessionId!=session || service.currentInputConnection!==connection) {
                        toast("输入框已切换，请重新长按资料"); return@launch
                    }
                    if (staged == null) {
                        toast("当前系统无法直接交付此附件，请在微信中选择接收人")
                        sharePreparedLibraryAttachment(service,prepared.uri,prepared.mime,prepared.file.name,target)
                        return@launch
                    }
                    contentUri = staged.uri
                    mediaFilesUri = staged.filesUri
                }
                // Some receivers read only after their own clipboard/attachment confirmation,
                // without retaining InputContentInfo's permission token. This per-URI grant
                // survives the IME view and grants no access to other library files.
                service.grantUriPermission(target,contentUri,Intent.FLAG_GRANT_READ_URI_PERMISSION)
                mediaFilesUri?.let { uri ->
                    runCatching { service.grantUriPermission(target,uri,Intent.FLAG_GRANT_READ_URI_PERMISSION) }
                        .onFailure { trace("media_files_grant_failed kind=${it.javaClass.simpleName}") }
                }
                val targetUid=service.packageManager.getApplicationInfo(target,0).uid
                trace("read_grant=${service.checkUriPermission(contentUri,-1,targetUid,Intent.FLAG_GRANT_READ_URI_PERMISSION)==android.content.pm.PackageManager.PERMISSION_GRANTED}")
                val content=InputContentInfo(contentUri,ClipDescription(prepared.file.name,arrayOf(prepared.mime)),null)
                when(LibraryAttachmentProtocol.commit(connection,editor,content,trace=::trace)) {
                    LibraryAttachmentProtocol.Result.ACCEPTED -> Unit
                    LibraryAttachmentProtocol.Result.UNCONFIRMED -> {
                        trace("unconfirmed_no_second_delivery")
                        toast("当前应用尚未确认接收，请先查看它的附件确认界面")
                    }
                    LibraryAttachmentProtocol.Result.REJECTED -> {
                        if(service.uiState.value.inputSessionId!=session || service.currentInputConnection!==connection) {
                            toast("输入框已切换，请重新长按资料");return@launch
                        }
                        trace("fallback_share target=$target")
                        toast("当前输入框不接收此附件，请在分享页选择接收人")
                        sharePreparedLibraryAttachment(service,prepared.uri,prepared.mime,prepared.file.name,target)
                    }
                }
            } catch(e:Exception) {
                if(e is kotlinx.coroutines.CancellationException)throw e
                Log.w("LibraryDelivery","failed kind=${e.javaClass.simpleName}")
                toast(if(e is LibraryDeliveryFiles.Unavailable)e.message.orEmpty() else "附件暂时无法使用，请检查网络或存储后重试")
            }
            finally {busy=false}
        }
    }
    private fun toast(message:String)=Toast.makeText(service,message,Toast.LENGTH_LONG).show()
}
