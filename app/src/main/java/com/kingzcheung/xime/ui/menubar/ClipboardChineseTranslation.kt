package com.kingzcheung.xime.ui.menubar

import androidx.compose.foundation.ExperimentalFoundationApi
import androidx.compose.foundation.combinedClickable
import androidx.compose.foundation.layout.*
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.kingzcheung.xime.clipboard.ClipboardTranslation
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Job
import kotlinx.coroutines.launch

/** Rendering and recomposition never request a translation. The user's click owns the job. */
@OptIn(ExperimentalFoundationApi::class)
@Composable
internal fun ClipboardChineseTranslation(source:String, translator:(suspend (String)->String)?=null) {
    key(source) {
        val context=LocalContext.current
        val scope=rememberCoroutineScope()
        var translated by remember { mutableStateOf("") }
        var failed by remember { mutableStateOf(false) }
        var running by remember { mutableStateOf(false) }
        var job by remember { mutableStateOf<Job?>(null) }
        when {
            running -> TextButton(onClick={job?.cancel()},
                modifier=Modifier.heightIn(min=44.dp).testTag("clipboard-translation-cancel")) {
                Text("正在翻译… 点击取消",fontSize=14.sp)
            }
            translated.isBlank() -> TextButton(onClick={
                if(!running) {
                    running=true;failed=false
                    job=scope.launch {
                        try { translated=translator?.invoke(source)?:ClipboardTranslation.translate(context,source) }
                        catch(e:CancellationException) { throw e }
                        catch(_:Exception) { failed=true }
                        finally { running=false }
                    }
                }
            },modifier=Modifier.heightIn(min=44.dp).testTag("clipboard-translation-start")) {
                Text(if(failed) "翻译暂不可用，点击重试" else "翻译为中文",fontSize=14.sp)
            }
            else -> Text(translated,color=MaterialTheme.colorScheme.primary,
                fontSize=14.sp,lineHeight=20.sp,maxLines=6,overflow=TextOverflow.Ellipsis,
                modifier=Modifier.fillMaxWidth().padding(horizontal=8.dp,vertical=6.dp)
                    .testTag("clipboard-translation-result")
                    .combinedClickable(onClick={},onLongClick={
                        val clipboard=context.getSystemService(android.content.Context.CLIPBOARD_SERVICE) as android.content.ClipboardManager
                        clipboard.setPrimaryClip(android.content.ClipData.newPlainText("中文译文",translated))
                    },onLongClickLabel="复制中文译文"))
        }
    }
}
