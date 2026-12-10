package com.kingzcheung.xime.library

import android.content.Context
import android.graphics.Bitmap
import android.graphics.Color as AndroidColor
import android.graphics.pdf.PdfRenderer
import android.os.ParcelFileDescriptor
import androidx.compose.foundation.Image
import androidx.compose.foundation.gestures.awaitEachGesture
import androidx.compose.foundation.gestures.awaitFirstDown
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.foundation.rememberScrollState
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalView
import androidx.compose.ui.unit.dp
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import java.io.File
import java.util.UUID

internal class LibraryPdfDocument(file:File):AutoCloseable {
    private val fd=ParcelFileDescriptor.open(file,ParcelFileDescriptor.MODE_READ_ONLY)
    private val pdf=try{PdfRenderer(fd)}catch(e:Exception){fd.close();throw e}
    val count=pdf.pageCount
    @Synchronized fun render(index:Int,large:Boolean=false):Bitmap=pdf.openPage(index).use { p->
        val factor=minOf((if(large)2000f else 1200f)/p.width,(if(large)2800f else 1800f)/p.height)
        Bitmap.createBitmap(maxOf(1,(p.width*factor).toInt()),maxOf(1,(p.height*factor).toInt()),Bitmap.Config.ARGB_8888).also { b->
            b.eraseColor(AndroidColor.WHITE);p.render(b,null,null,PdfRenderer.Page.RENDER_MODE_FOR_DISPLAY)
        }
    }
    @Synchronized override fun close(){pdf.close();fd.close()}
}

object LibraryPdfPages {
    /** Whole original page, not a crop of the current viewport; never added to cloud library. */
    fun export(context:Context,pdf:File,page:Int):File {
        val root=File(context.cacheDir,"ReplyLibraryPages").apply{mkdirs()}
        root.listFiles()?.filter{it.isFile&&it.lastModified()<System.currentTimeMillis()-86400000}?.forEach{it.delete()}
        val output=File(root,"page-${page+1}-${UUID.randomUUID()}.png")
        LibraryPdfDocument(pdf).use { document->
            val bitmap=document.render(page,true)
            try {output.outputStream().use{check(bitmap.compress(Bitmap.CompressFormat.PNG,100,it))}}
            catch(e:Exception){output.delete();throw e}
            finally {bitmap.recycle()}
        }
        return output
    }
}

@Composable
internal fun ContinuousPdfPreview(file:File,onPage:((File,Int)->Unit)?) {
    val context=LocalContext.current;val scope=rememberCoroutineScope()
    var document by remember(file.path){mutableStateOf<LibraryPdfDocument?>(null)}
    var error by remember(file.path){mutableStateOf("")};var exporting by remember{mutableStateOf(false)}
    var zoom by remember(file.path){mutableFloatStateOf(1f)}
    val list=rememberLazyListState()
    LaunchedEffect(file.path){try{document=withContext(Dispatchers.IO){LibraryPdfDocument(file)}}catch(_:Exception){error="无法打开 PDF，文件可能损坏或需要密码"}}
    DisposableEffect(document){val d=document;onDispose{d?.close()}}
    fun sendPage(index:Int) {
        if(exporting)return
        if(onPage!=null)onPage(file,index)
        else scope.launch {
            exporting=true
            try {val png=withContext(Dispatchers.IO){LibraryPdfPages.export(context,file,index)};shareLibraryAttachment(context,png,"image/png","第${index+1}页.png")}
            catch(_:Exception){error="此页生成失败，请重试"}finally{exporting=false}
        }
    }
    Column(Modifier.fillMaxSize()) {
        Row(Modifier.fillMaxWidth().height(40.dp),verticalAlignment=Alignment.CenterVertically,horizontalArrangement=Arrangement.SpaceBetween){
            Text("${list.firstVisibleItemIndex+1}/${document?.count?:0} · 按住页内 3 秒发图片",style=MaterialTheme.typography.labelSmall)
            TextButton(onClick={zoom=(zoom-.5f).coerceAtLeast(1f)},contentPadding=PaddingValues(0.dp),modifier=Modifier.width(40.dp)){Text("−")}
            TextButton(onClick={zoom=(zoom+.5f).coerceAtMost(3f)},contentPadding=PaddingValues(0.dp),modifier=Modifier.width(40.dp)){Text("＋")}
        }
        if(error.isNotBlank())Text(error,color=MaterialTheme.colorScheme.error)
        if(exporting)LinearProgressIndicator(Modifier.fillMaxWidth())
        val doc=document
        if(doc==null&&error.isBlank())CircularProgressIndicator()
        if(doc!=null)BoxWithConstraints(Modifier.weight(1f).fillMaxWidth()) {
            val width=maxWidth*zoom
            Row(Modifier.fillMaxSize().horizontalScroll(rememberScrollState())) {
                LazyColumn(state=list,modifier=Modifier.width(width).fillMaxHeight(),verticalArrangement=Arrangement.spacedBy(8.dp)) {
                    items(doc.count,key={it}) {page->PdfPageItem(doc,page){sendPage(page)}}
                }
            }
        }
    }
}

@Composable
private fun PdfPageItem(doc:LibraryPdfDocument,page:Int,onHold:()->Unit) {
    var bitmap by remember(doc,page){mutableStateOf<Bitmap?>(null)}
    var failed by remember{mutableStateOf(false)};var holding by remember{mutableStateOf(false)}
    val action by rememberUpdatedState(onHold);val view=LocalView.current
    LaunchedEffect(doc,page){try{bitmap=withContext(Dispatchers.IO){doc.render(page)}}catch(_:Exception){failed=true}}
    Column(Modifier.fillMaxWidth()) {
        Text("第 ${page+1} 页",style=MaterialTheme.typography.labelSmall)
        val b=bitmap
        if(b==null)Box(Modifier.fillMaxWidth().aspectRatio(.707f),contentAlignment=Alignment.Center){if(failed)Text("此页无法读取")else CircularProgressIndicator()}
        else Box(Modifier.fillMaxWidth().aspectRatio(b.width.toFloat()/b.height).pointerInput(doc,page) {
            awaitEachGesture {
                val down=awaitFirstDown(requireUnconsumed=false)
                holding=true
                try {
                    val cancelled=withTimeoutOrNull(3000L) {
                        var stop=false
                        while(!stop) {
                            val event=awaitPointerEvent()
                            val c=event.changes.firstOrNull{it.id==down.id}
                            stop=c==null||!c.pressed||c.isConsumed||event.changes.count{it.pressed}>1||
                                (c.position-down.position).getDistance()>viewConfiguration.touchSlop
                        };true
                    }
                    if(cancelled==null){currentEvent.changes.forEach{it.consume()};holding=false;view.performHapticFeedback(android.view.HapticFeedbackConstants.LONG_PRESS);action()}
                } finally {holding=false}
            }
        }) {
            Image(b.asImageBitmap(),"PDF 第 ${page+1} 页，长按三秒发送整页图片",Modifier.fillMaxSize())
            if(holding)Surface(color=MaterialTheme.colorScheme.surface.copy(alpha=.92f),modifier=Modifier.align(Alignment.TopCenter)){Text("继续按住，满 3 秒发送本页图片",Modifier.padding(8.dp),style=MaterialTheme.typography.labelSmall)}
        }
    }
}
