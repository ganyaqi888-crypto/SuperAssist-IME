package com.kingzcheung.xime.library

import android.content.ClipData
import android.content.ClipboardManager
import android.content.Context
import android.content.Intent
import androidx.compose.foundation.clickable
import androidx.compose.foundation.combinedClickable
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.lazy.grid.GridCells
import androidx.compose.foundation.lazy.grid.GridItemSpan
import androidx.compose.foundation.lazy.grid.LazyVerticalGrid
import androidx.compose.foundation.lazy.grid.items
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Modifier
import androidx.compose.ui.Alignment
import androidx.compose.ui.layout.ContentScale
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.PlayCircle
import androidx.compose.material.icons.filled.Image
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.core.content.FileProvider
import coil.compose.AsyncImage
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import java.io.File
import androidx.lifecycle.repeatOnLifecycle

internal val kindLabels = linkedMapOf("" to "全部", "text" to "文字", "image" to "图片", "file" to "文件", "video" to "视频")
internal fun sizeLabel(bytes: Long) = if(bytes>=1024*1024) "%.1f MB".format(bytes/1048576.0) else "${(bytes+1023)/1024} KB"

@Composable
private fun MediaCover(store:LibraryStore,r:LibraryRecord,busy:Boolean,modifier:Modifier) {
    val cover by produceState<File?>(null,r.hash,busy) { value=withContext(Dispatchers.IO){LibraryPreview.generate(store,r)} }
    Box(modifier,contentAlignment=Alignment.Center) {
        if(cover!=null) AsyncImage(model=cover,contentDescription=if(r.kind=="video") "视频封面" else "图片预览",modifier=Modifier.fillMaxSize(),contentScale=ContentScale.Crop)
        else Column(horizontalAlignment=Alignment.CenterHorizontally) {
            Icon(Icons.Default.Image,contentDescription=null,modifier=Modifier.size(32.dp))
            Text(if(busy) "正在载入预览…" else "预览暂不可用",style=MaterialTheme.typography.labelSmall)
        }
        if(r.kind=="video") Surface(color=Color.Black.copy(alpha=.45f),shape=MaterialTheme.shapes.extraLarge) {
            Icon(Icons.Default.PlayCircle,contentDescription="视频",tint=Color.White,modifier=Modifier.padding(4.dp).size(36.dp))
        }
    }
}

@Composable
fun LibraryPanel(onClose: ()->Unit, onInsert: (String)->Unit, onAttachment:((LibraryRecord)->Unit)?=null,onPdfPage:((File,Int)->Unit)?=null) {
    val context=LocalContext.current
    var detail by remember{mutableStateOf(false)}
    var reset by remember{mutableIntStateOf(0)}
    Surface(Modifier.fillMaxSize(),color=MaterialTheme.colorScheme.background) {
        Column(Modifier.fillMaxSize().padding(horizontal=12.dp)) {
            Row(Modifier.fillMaxWidth().height(48.dp),horizontalArrangement=Arrangement.SpaceBetween) {
                TextButton(onClick={if(detail)reset++ else onClose()}) { Text(if(detail)"返回列表" else "返回") }
                Text(if(detail)"资料预览" else "常用资料",Modifier.padding(top=12.dp),style=MaterialTheme.typography.titleSmall)
                TextButton(onClick={ LibraryActivity.open(context) }) { Text("管理 / 搜索") }
            }
            LibraryBrowser(compact=true,onAttachment=onAttachment,onPdfPage=onPdfPage,onInsert={ onInsert(it); onClose() },resetToken=reset,onDetailChanged={detail=it})
        }
    }
}

internal fun groupLabel(c: LibraryRecord) = "${kindLabels[LibraryGroups.scope(c)]} · ${c.title}"

@Composable
internal fun CategoryPicker(categories: List<LibraryRecord>, selected: String, onSelect:(String)->Unit, all: Boolean=false) {
    var expanded by remember { mutableStateOf(false) }
    Box {
        TextButton(onClick={expanded=true}) { Text((if(all && selected=="*") "所有分类" else categories.firstOrNull{it.id==selected}?.let(::groupLabel) ?: "未分类")+" ▾",maxLines=1,overflow=TextOverflow.Ellipsis,modifier=Modifier.widthIn(max=146.dp)) }
        DropdownMenu(expanded=expanded,onDismissRequest={expanded=false}) {
            if(all) DropdownMenuItem(text={Text("所有分类")},onClick={onSelect("*");expanded=false})
            DropdownMenuItem(text={Text("未分类")},onClick={onSelect("");expanded=false})
            categories.forEach { c -> DropdownMenuItem(text={Text(groupLabel(c))},onClick={onSelect(c.id);expanded=false}) }
        }
    }
}

@Composable
internal fun ColumnScope.LibraryBrowser(compact:Boolean=false,onInsert:((String)->Unit)?=null,
    onPdfPage:((File,Int)->Unit)?=null,onAttachment:((LibraryRecord)->Unit)?=null,onEdit:((LibraryRecord)->Unit)?=null,onNew:(()->Unit)?=null,onCloud:(()->Unit)?=null,
    resetToken:Int=0,onDetailChanged:((Boolean)->Unit)?=null,suppliedStore:LibraryStore?=null,initialRevision:String?=null) {
    val context=LocalContext.current
    val initialized by produceState<LibraryStore?>(suppliedStore,suppliedStore,resetToken) { value=suppliedStore?:withContext(Dispatchers.IO){LibraryStore.get(context)} }
    val store=suppliedStore ?: initialized
    if(store==null) { Box(Modifier.weight(1f).fillMaxWidth(),contentAlignment=Alignment.Center){CircularProgressIndicator()};return }
    val heads by store.heads.collectAsState(); val status by store.status.collectAsState(); val busy by store.busy.collectAsState()
    val scope=rememberCoroutineScope()
    var category by remember { mutableStateOf("*") }; var kind by remember { mutableStateOf("") }; var search by remember { mutableStateOf("") }
    var selected by remember { mutableStateOf<LibraryRecord?>(null) }; var error by remember { mutableStateOf("") }
    var compactMenu by remember { mutableStateOf("") }
    LaunchedEffect(resetToken,initialRevision){selected=heads.firstOrNull{it.revision==initialRevision&&!it.deleted};compactMenu=""}
    LaunchedEffect(selected?.revision){onDetailChanged?.invoke(selected!=null)}
    var cachedTick by remember { mutableIntStateOf(0) }
    val categories=remember(heads,kind) { LibraryGroups.active(heads,kind) }
    val ids=remember(categories) { categories.mapTo(hashSetOf()) { it.id } }
    LaunchedEffect(ids,category) { if(category!="" && category!="*" && category !in ids) category="*" }
    val lifecycle=androidx.lifecycle.compose.LocalLifecycleOwner.current.lifecycle
    LaunchedEffect(lifecycle) {
        lifecycle.repeatOnLifecycle(androidx.lifecycle.Lifecycle.State.STARTED) {
            while(true) { LibrarySync.auto(store);delay(30000) }
        }
    }
    fun useRecord(r:LibraryRecord) {
        if(r.kind=="text") {
            if(onInsert!=null) onInsert(r.text) else {
                (context.getSystemService(Context.CLIPBOARD_SERVICE)as ClipboardManager).setPrimaryClip(ClipData.newPlainText(r.title,r.text))
                android.widget.Toast.makeText(context,"已复制文字",android.widget.Toast.LENGTH_SHORT).show()
            }
        } else if(onAttachment!=null) onAttachment(r)
        else scope.launch {
            runCatching { val f=store.file(r)?:LibrarySync.fetch(store,r);shareLibraryFile(context,r,f) }
                .onFailure { error="附件暂时无法使用，请重试" }
        }
    }
    if(selected!=null) {
        val r=selected!!
        if(!compact) Row(Modifier.fillMaxWidth(),horizontalArrangement=Arrangement.SpaceBetween) {
            TextButton(onClick={selected=null;error=""}) { Text("返回列表") }
            onEdit?.let { TextButton(onClick={it(r);selected=null}) { Text("编辑") } }
        }
        if(store.clipboard) {
            var saving by remember(r.revision){mutableStateOf(false)}
            Button(enabled=!saving,onClick={scope.launch {
                saving=true
                try {
                    if(r.hash.isNotEmpty() && store.file(r)==null) LibrarySync.fetch(store,r)
                    withContext(Dispatchers.IO){store.favorite(r)}
                    LibrarySync.auto(context)
                    android.widget.Toast.makeText(context,"已独立收藏到资料库",android.widget.Toast.LENGTH_SHORT).show()
                } catch(e:Exception) { error="收藏未完成：${e.message}" }
                finally {saving=false}
            }}) {Text(if(saving) "正在收藏…" else "收藏到资料库")}
        }
        var file by remember(r.revision){mutableStateOf(store.file(r))}
        var loading by remember(r.revision){mutableStateOf(r.kind!="text"&&file==null)}
        var retry by remember(r.revision){mutableIntStateOf(0)}
        LaunchedEffect(r.revision,retry) {
            if(r.kind!="text"&&file==null){loading=true;runCatching{LibrarySync.fetch(store,r)}.onSuccess{file=it}.onFailure{error=it.message.orEmpty()};loading=false}
        }
        if(r.kind=="text") Column(Modifier.weight(1f).fillMaxWidth().verticalScroll(rememberScrollState())) {
            Text(r.title,style=MaterialTheme.typography.titleMedium);Text(r.text,Modifier.padding(vertical=12.dp))
        } else Box(Modifier.weight(1f).fillMaxWidth(),contentAlignment=Alignment.Center) {
            if(loading) Column(horizontalAlignment=Alignment.CenterHorizontally){CircularProgressIndicator();Text("正在下载预览…",style=MaterialTheme.typography.bodySmall)}
            else if(file!=null) LibraryInlinePreview(file!!,r,compact,onPdfPage)
            else TextButton(onClick={error="";retry++}){Text("重试读取资料")}
        }
        if(!compact&&r.kind!="text") {
            Text("${r.filename} · ${sizeLabel(r.bytes)}",style=MaterialTheme.typography.bodySmall)
            var keep by remember(r.hash){mutableStateOf(r.hash in store.offlineHashes())}
            Row(verticalAlignment=Alignment.CenterVertically){Checkbox(keep,{keep=it;store.keepOffline(r,it)});Text("离线保留",style=MaterialTheme.typography.bodySmall)}
        }
        if(error.isNotEmpty()) Text(error,color=MaterialTheme.colorScheme.error,maxLines=2,style=MaterialTheme.typography.bodySmall)
        Text("返回列表长按资料，即可使用",style=MaterialTheme.typography.labelSmall,modifier=Modifier.align(Alignment.CenterHorizontally))
        Spacer(Modifier.height(8.dp)); return
    }
    if(!compact) OutlinedTextField(value=search,onValueChange={search=it},label={Text("搜索标题、正文或文件名")},singleLine=true,modifier=Modifier.fillMaxWidth())
    Row(Modifier.fillMaxWidth().then(if(compact)Modifier.height(48.dp)else Modifier),horizontalArrangement=Arrangement.SpaceBetween) {
        if(compact) TextButton(onClick={compactMenu=if(compactMenu=="category") "" else "category"}) {
            Text((if(category=="*") "所有分类" else categories.firstOrNull{it.id==category}?.let(::groupLabel)?:"未分类")+" ▾",maxLines=1,overflow=TextOverflow.Ellipsis,modifier=Modifier.widthIn(max=140.dp))
        } else CategoryPicker(categories,category,{category=it},all=true)
        if(compact) {
            TextButton(onClick={compactMenu=if(compactMenu=="kind") "" else "kind"}){Text("${kindLabels[kind]} ▾")}
        }
        if(onNew!=null) TextButton(onClick=onNew) {Text("＋ 添加")}
        TextButton(enabled=!busy,onClick={if(!store.prefs.getBoolean("sync",false)) { if(onCloud!=null) onCloud() else LibraryActivity.open(context,true) } else scope.launch { LibrarySync.sync(store) }}) { Text(if(busy) "同步中" else "同步") }
    }
    if(compact&&compactMenu.isNotEmpty()) {
        val options=if(compactMenu=="kind")kindLabels.toList() else listOf("*" to "所有分类","" to "未分类")+categories.map{it.id to groupLabel(it)}
        LazyColumn(Modifier.weight(1f).fillMaxWidth()) {
            items(options,key={it.first}){(key,label)->TextButton(onClick={if(compactMenu=="kind")kind=key else category=key;compactMenu=""},modifier=Modifier.fillMaxWidth().heightIn(min=48.dp)) {
                Text((if(key==if(compactMenu=="kind")kind else category)"✓  " else "")+label,maxLines=1,overflow=TextOverflow.Ellipsis)
            }}
        }
        return
    }
    if(!compact) Row(Modifier.fillMaxWidth().horizontalScroll(rememberScrollState()),horizontalArrangement=Arrangement.spacedBy(6.dp)) {
        kindLabels.forEach { (key,label) -> FilterChip(selected=kind==key,onClick={kind=key},label={Text(label)}) }
    }
    if(!compact||status.startsWith("同步未完成")) Text(status,style=MaterialTheme.typography.labelSmall,maxLines=if(compact)1 else 2,overflow=TextOverflow.Ellipsis,modifier=Modifier.padding(bottom=4.dp))
    if(busy) LinearProgressIndicator(Modifier.fillMaxWidth())
    val visible=heads.filter { !it.deleted && it.kind!="category" && (kind.isEmpty()||it.kind==kind) &&
        (category=="*" || it.category==category || (category.isEmpty() && it.category !in ids)) &&
        (search.isBlank() || listOf(it.title,it.text,it.filename).any {s->s.contains(search,true)}) }
    if(visible.isEmpty()) Box(Modifier.weight(1f).fillMaxWidth()) { Text(if(heads.none{!it.deleted&&it.kind!="category"}) "还没有常用资料\n从其他应用分享给「${androidx.compose.ui.res.stringResource(com.kingzcheung.xime.R.string.library_share_label)}」，或在管理中添加" else "没有匹配的资料",Modifier.padding(16.dp)) }
    else LazyVerticalGrid(columns=GridCells.Fixed(2),modifier=Modifier.weight(1f).fillMaxWidth(),verticalArrangement=Arrangement.spacedBy(8.dp),horizontalArrangement=Arrangement.spacedBy(8.dp)) {
        items(visible.sortedBy{if(it.kind in setOf("image","video"))0 else 1},key={it.revision},span={ GridItemSpan(if(it.kind in setOf("image","video"))1 else 2) }) { r ->
            Card(Modifier.fillMaxWidth().combinedClickable(onClick={selected=r;error=""},
                onLongClickLabel=if(r.kind=="text")"填入文字" else "使用附件",onLongClick={useRecord(r)})) {
                if(r.kind in setOf("image","video")) {
                    MediaCover(store,r,busy,Modifier.fillMaxWidth().height(if(compact)88.dp else 130.dp))
                    Text("${kindLabels[r.kind]} · ${sizeLabel(r.bytes)} · ${if(store.file(r)==null) "云端" else "本机"}",Modifier.padding(8.dp),style=MaterialTheme.typography.labelSmall,maxLines=1)
                    if(heads.count {it.id==r.id}>1) Text("存在同时修改的版本",Modifier.padding(horizontal=8.dp),style=MaterialTheme.typography.labelSmall,color=MaterialTheme.colorScheme.error)
                } else {
                Row(Modifier.padding(10.dp),horizontalArrangement=Arrangement.spacedBy(10.dp)) {
                    Column(Modifier.weight(1f)) {
                        Text(r.title,maxLines=1,overflow=TextOverflow.Ellipsis,style=MaterialTheme.typography.titleSmall)
                        Text(if(r.kind=="text") r.text else "${kindLabels[r.kind]} · ${sizeLabel(r.bytes)} · ${if(store.file(r)==null) "云端" else "本机可用"}",maxLines=2,overflow=TextOverflow.Ellipsis,style=MaterialTheme.typography.bodySmall)
                        if(heads.count {it.id==r.id}>1) Text("同时修改的版本 · 编辑前请核对",style=MaterialTheme.typography.labelSmall,color=MaterialTheme.colorScheme.error)
                    }
                }
                }
            }
        }
    }
}
