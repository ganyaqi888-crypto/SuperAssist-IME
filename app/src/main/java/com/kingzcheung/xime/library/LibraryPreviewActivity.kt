package com.kingzcheung.xime.library

import android.content.ClipData
import android.content.Context
import android.content.Intent
import android.graphics.Bitmap
import android.graphics.pdf.PdfRenderer
import android.os.Bundle
import android.os.ParcelFileDescriptor
import android.widget.MediaController
import android.widget.VideoView
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.compose.foundation.Image
import androidx.compose.foundation.gestures.detectTapGestures
import androidx.compose.foundation.gestures.detectTransformGestures
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clipToBounds
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.unit.dp
import androidx.compose.ui.viewinterop.AndroidView
import androidx.core.content.FileProvider
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.LifecycleEventObserver
import androidx.lifecycle.compose.LocalLifecycleOwner
import coil.compose.AsyncImage
import com.kingzcheung.xime.ui.theme.XimeTheme
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import java.io.File

internal fun shareLibraryFile(context:Context,r:LibraryRecord,file:File) {
    shareLibraryAttachment(context,file,r.mime,r.filename)
}
internal fun shareLibraryAttachment(context:Context,file:File,mime:String,filename:String) {
    val uri=FileProvider.getUriForFile(context,"${context.packageName}.library_files",file,filename)
    sharePreparedLibraryAttachment(context,uri,mime,filename)
}
internal fun sharePreparedLibraryAttachment(context:Context,uri:android.net.Uri,mime:String,filename:String,targetPackage:String?=null) {
    val send=Intent(Intent.ACTION_SEND).setType(mime).putExtra(Intent.EXTRA_STREAM,uri)
        .addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION).apply{clipData=ClipData.newRawUri(filename,uri)}
    if(!targetPackage.isNullOrBlank()) {
        try {
            context.startActivity(Intent(send).setPackage(targetPackage).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK))
            return
        } catch(_:android.content.ActivityNotFoundException) { /* Offer the chooser only when the current app cannot handle ACTION_SEND. */ }
    }
    context.startActivity(Intent.createChooser(send,"选择应用与接收人，确认后发送").addFlags(Intent.FLAG_ACTIVITY_NEW_TASK))
}

/** Draws inside the existing keyboard or manager; does not launch an activity. */
@Composable
internal fun LibraryInlinePreview(file:File,r:LibraryRecord,compact:Boolean,onPdfPage:((File,Int)->Unit)?=null) {
    when {
        r.kind=="image" -> Column(Modifier.fillMaxSize()) {
            Box(Modifier.weight(1f)){ZoomBox{modifier->AsyncImage(model=file,contentDescription="图片预览，可双指缩放",contentScale=ContentScale.Fit,modifier=modifier)}}
            Text("双指缩放 · 拖动查看 · 双击复位",Modifier.align(Alignment.CenterHorizontally),style=MaterialTheme.typography.labelSmall)
        }
        r.kind=="video" -> VideoPreview(file,compact)
        r.mime=="application/pdf"||r.filename.endsWith(".pdf",true) -> ContinuousPdfPreview(file,onPdfPage)
        else -> DocumentPreview(file,r)
    }
}

@Composable
private fun ZoomBox(content:@Composable (Modifier)->Unit) {
    var scale by remember{mutableFloatStateOf(1f)};var offset by remember{mutableStateOf(Offset.Zero)}
    Box(Modifier.fillMaxSize().clipToBounds().pointerInput(Unit){detectTapGestures(onDoubleTap={scale=1f;offset=Offset.Zero})}
        .pointerInput(Unit){detectTransformGestures{_,pan,zoom,_->scale=(scale*zoom).coerceIn(1f,6f);offset=if(scale<=1f)Offset.Zero else (offset+pan).let{Offset(it.x.coerceIn(-size.width*(scale-1)/2,size.width*(scale-1)/2),it.y.coerceIn(-size.height*(scale-1)/2,size.height*(scale-1)/2))}}}) {
        content(Modifier.fillMaxSize().graphicsLayer{scaleX=scale;scaleY=scale;translationX=offset.x;translationY=offset.y})
    }
}

@Composable
private fun VideoPreview(file:File,compact:Boolean) {
    val context=androidx.compose.ui.platform.LocalContext.current
    val video=remember(file.path){VideoView(context)};val lifecycle=LocalLifecycleOwner.current.lifecycle
    var error by remember{mutableStateOf("")}
    var position by remember{mutableIntStateOf(0)};var duration by remember{mutableIntStateOf(0)}
    LaunchedEffect(video){while(true){runCatching{duration=maxOf(0,video.duration);position=maxOf(0,video.currentPosition)};kotlinx.coroutines.delay(500)}}
    DisposableEffect(video,lifecycle) {
        val observer=LifecycleEventObserver{_,event->if(event==Lifecycle.Event.ON_STOP)video.pause()}
        lifecycle.addObserver(observer)
        onDispose {lifecycle.removeObserver(observer);video.stopPlayback()}
    }
    Column(Modifier.fillMaxSize()) {
        AndroidView(factory={video.apply {
            if(!compact)setMediaController(MediaController(context).also{it.setAnchorView(this)})
            setOnPreparedListener{start()}
            setOnErrorListener{_,_,_->error="系统无法解码此视频，可返回后使用兼容播放器";true}
            setVideoPath(file.absolutePath)
        }},modifier=Modifier.weight(1f).fillMaxWidth())
        if(error.isNotBlank())Text(error,color=MaterialTheme.colorScheme.error)
        Row(Modifier.fillMaxWidth().height(48.dp),verticalAlignment=Alignment.CenterVertically) {
            TextButton(onClick={video.start()}){Text("播放")}
            TextButton(onClick={video.pause()}){Text("暂停")}
            Slider(value=if(duration>0)(position.toFloat()/duration).coerceIn(0f,1f)else 0f,onValueChange={video.seekTo((it*duration).toInt())},enabled=duration>0,modifier=Modifier.weight(1f))
            Text("${position/1000}s",style=MaterialTheme.typography.labelSmall)
        }
    }
}

@Composable
private fun DocumentPreview(file:File,r:LibraryRecord) {
    val ext=r.filename.substringAfterLast('.',"").lowercase()
    if(ext in setOf("doc","docx","xls","xlsx","ppt","pptx","odt","ods","odp","rtf")) {
        LibraryOfficePreview(file,r.filename)
        return
    }
    var text by remember{mutableStateOf("正在读取文件…")}
    LaunchedEffect(file.path){text=withContext(Dispatchers.IO){runCatching {
        when {
            r.mime.startsWith("text/")||ext in setOf("txt","md","csv","json","log") -> file.inputStream().use{it.readNBytes(200000).toString(Charsets.UTF_8)}+if(file.length()>200000)"\n……仅预览前 200 KB" else ""
            else -> "此格式暂不支持内置预览。支持图片、视频、PDF、文本，以及常见 Office 文档预览。"
        }
    }.getOrElse{"无法预览：${it.message}"}}}
    Text(text,Modifier.fillMaxSize().verticalScroll(rememberScrollState()).padding(12.dp),style=MaterialTheme.typography.bodyMedium)
}
