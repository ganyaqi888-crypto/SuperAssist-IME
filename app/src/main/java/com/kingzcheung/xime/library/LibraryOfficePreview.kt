package com.kingzcheung.xime.library

import android.annotation.SuppressLint
import android.graphics.Color
import android.net.Uri
import android.webkit.*
import androidx.compose.foundation.layout.*
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.viewinterop.AndroidView
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import java.io.ByteArrayInputStream
import java.io.File
import java.util.zip.ZipFile

/** Offline WASM renderer. This WebView has no Android bridge and cannot access network/files. */
@SuppressLint("SetJavaScriptEnabled")
@Composable
internal fun LibraryOfficePreview(file:File,filename:String) {
    val context=LocalContext.current
    var checked by remember(file.path){mutableStateOf(false)}
    var error by remember(file.path){mutableStateOf("")}
    LaunchedEffect(file.path) {
        try {
            withContext(Dispatchers.IO) {
                require(file.length() in 1..(32L*1024*1024)){"文档超过 32 MB，暂不支持内置排版预览"}
                if(filename.substringAfterLast('.').lowercase() in setOf("docx","xlsx","pptx","odt","ods","odp")) {
                    ZipFile(file).use {zip->
                        require(zip.size()<=12000){"文档项目过多"}
                        var total=0L
                        zip.entries().asSequence().forEach {e->
                            require(e.size in 0..(64L*1024*1024)){"文档内部资源过大"}
                            total+=e.size;require(total<=128L*1024*1024){"文档解压内容过大"}
                        }
                    }
                }
            }
            checked=true
        } catch(e:Exception){error=e.message?:"无法读取此文档"}
    }
    if(error.isNotEmpty()){Text(error);return}
    if(!checked){CircularProgressIndicator();return}
    val web=remember(file.path) { WebView(context).apply {
        setBackgroundColor(Color.WHITE)
        settings.javaScriptEnabled=true
        settings.allowFileAccess=false;settings.allowContentAccess=false
        settings.domStorageEnabled=false;settings.databaseEnabled=false
        settings.mixedContentMode=WebSettings.MIXED_CONTENT_NEVER_ALLOW
        settings.setSupportMultipleWindows(false)
        settings.setSupportZoom(true);settings.builtInZoomControls=true;settings.displayZoomControls=false
        settings.cacheMode=WebSettings.LOAD_NO_CACHE
        isVerticalScrollBarEnabled=true
        webViewClient=object:WebViewClient() {
            override fun shouldOverrideUrlLoading(view:WebView,request:WebResourceRequest):Boolean =
                request.isForMainFrame || request.url.toString() !in setOf("about:srcdoc","about:blank")
            override fun shouldInterceptRequest(view:WebView,request:WebResourceRequest):WebResourceResponse? {
                val u=request.url
                if(u.toString() in setOf("about:srcdoc","about:blank"))return null
                fun empty()=WebResourceResponse("text/plain","UTF-8",ByteArrayInputStream(ByteArray(0)))
                if(u.scheme!="https"||u.host!="cyime-office.invalid"||request.method!="GET")return empty()
                return try {
                    when(u.path) {
                        "/document"->WebResourceResponse("application/octet-stream",null,file.inputStream())
                        "/pictures"->WebResourceResponse("application/json","UTF-8",ByteArrayInputStream(
                            (if(filename.endsWith(".pptx",true))runCatching{OfficePicturePreview.pptx(file)}.getOrDefault("[]")else "[]").toByteArray()))
                        "/index.html","/viewer.js","/worker.js","/index.js","/odr-core.mjs","/odr-core.wasm" -> {
                            val name=u.lastPathSegment!!
                            val mime=when {name.endsWith("wasm")->"application/wasm";name.endsWith("html")->"text/html";else->"text/javascript"}
                            WebResourceResponse(mime,if(name.endsWith("wasm"))null else "UTF-8",context.assets.open("library-office/$name"))
                        }
                        else->empty()
                    }
                } catch(_:Exception){empty()}
            }
        }
        setDownloadListener { _,_,_,_,_-> }
        loadUrl("https://cyime-office.invalid/index.html?name="+Uri.encode(filename))
    }}
    DisposableEffect(web){onDispose{web.stopLoading();web.loadUrl("about:blank");web.destroy()}}
    AndroidView(factory={web},modifier=Modifier.fillMaxSize())
}
