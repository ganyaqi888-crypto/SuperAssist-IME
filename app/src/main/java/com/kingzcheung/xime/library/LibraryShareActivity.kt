package com.kingzcheung.xime.library

import android.app.Application
import android.content.Intent
import android.net.Uri
import android.os.Bundle
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.activity.viewModels
import androidx.compose.foundation.layout.*
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Modifier
import androidx.compose.ui.unit.dp
import androidx.lifecycle.AndroidViewModel
import androidx.lifecycle.viewModelScope
import com.kingzcheung.xime.ui.theme.XimeTheme
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

/** Explicit system share target. Copies granted URIs before returning to the sender. */
class LibraryShareActivity:ComponentActivity() {
    private val model:LibraryShareModel by viewModels()
    override fun onNewIntent(intent:Intent) {
        super.onNewIntent(intent); setIntent(intent); model.importAdditional(intent)
    }
    override fun onCreate(savedInstanceState:Bundle?) {
        super.onCreate(savedInstanceState)
        model.importOnce(intent)
        setContent { XimeTheme { Surface(Modifier.fillMaxSize()) {
            val status by model.status.collectAsState()
            val finished by model.finished.collectAsState()
            val savedItems by model.savedItems.collectAsState()
            val cloudStatus by model.cloudStatus.collectAsState()
            Column(Modifier.fillMaxSize().systemBarsPadding().padding(24.dp),verticalArrangement=Arrangement.Center) {
                Text(androidx.compose.ui.res.stringResource(com.kingzcheung.xime.R.string.library_share_label),style=MaterialTheme.typography.headlineSmall)
                Spacer(Modifier.height(20.dp))
                Text(status)
                if(savedItems.isNotEmpty()) {
                    Spacer(Modifier.height(12.dp))
                    Text("保存位置：长期收藏 · 当前资料库",style=MaterialTheme.typography.bodyMedium)
                    savedItems.take(5).forEach { item ->
                        Text("${when(item.kind){"image"->"图片";"video"->"视频";"text"->"文字";else->"文件"}} · ${item.title}",maxLines=2)
                    }
                    Text(cloudStatus,style=MaterialTheme.typography.bodySmall)
                }
                if(!finished) {Spacer(Modifier.height(16.dp));LinearProgressIndicator(Modifier.fillMaxWidth())}
                if(finished) {
                    Spacer(Modifier.height(16.dp))
                    Text("本机收藏与云端同步分别显示。图片、视频和文件可在资料库中按类型查看。",style=MaterialTheme.typography.bodySmall)
                    if(savedItems.isNotEmpty()) Button(onClick={LibraryActivity.open(this@LibraryShareActivity,previewRevision=savedItems.first().revision);finish()},modifier=Modifier.fillMaxWidth()){Text("查看刚收藏的内容")}
                    TextButton(onClick={finish()},modifier=Modifier.fillMaxWidth()){Text("完成，返回原应用")}
                    TextButton(onClick={LibraryActivity.open(this@LibraryShareActivity);finish()},modifier=Modifier.fillMaxWidth()){Text("查看资料库 / 调整分类")}
                }
            }
        } } }
    }
}

class LibraryShareModel(app:Application):AndroidViewModel(app) {
    val status=MutableStateFlow("正在保存分享的资料…")
    val finished=MutableStateFlow(false)
    val savedItems=MutableStateFlow<List<LibraryRecord>>(emptyList())
    val cloudStatus=MutableStateFlow("尚未开始云端同步")
    private var started=false
    private val importGate=kotlinx.coroutines.sync.Mutex()
    fun importAdditional(intent:Intent) { enqueue(intent) }
    @Suppress("DEPRECATION")
    fun importOnce(intent:Intent) {
        if(started)return
        started=true
        enqueue(intent)
    }
    @Suppress("DEPRECATION")
    private fun enqueue(intent:Intent) {
        viewModelScope.launch {
            importGate.lock()
            finished.value=false; savedItems.value=emptyList(); status.value="正在保存分享的资料…"
            cloudStatus.value="尚未开始云端同步"
            try {
                require(intent.action in setOf(Intent.ACTION_SEND,Intent.ACTION_SEND_MULTIPLE,Intent.ACTION_VIEW)) { "请从原应用的分享或更多打开方式重试" }
                val streams=if(intent.action==Intent.ACTION_SEND_MULTIPLE)
                    intent.getParcelableArrayListExtra<Uri>(Intent.EXTRA_STREAM).orEmpty()
                    else listOfNotNull(intent.getParcelableExtra<Uri>(Intent.EXTRA_STREAM))
                val uris=(streams+listOfNotNull(intent.data.takeIf { intent.action==Intent.ACTION_VIEW })+buildList {
                    intent.clipData?.let { clip->for(i in 0 until clip.itemCount)clip.getItemAt(i).uri?.let{add(it)} }
                }).distinct()
                require(uris.size<=50){"一次最多收藏 50 个附件，请分批分享"}
                val store=withContext(Dispatchers.IO){LibraryStore.get(getApplication())}
                var saved=0;var failed=0;val imported=mutableListOf<LibraryRecord>()
                withContext(Dispatchers.IO) {
                    for((index,uri) in uris.withIndex()) {
                        status.value="正在收藏 ${index+1}/${uris.size}…"
                        runCatching{
                            store.import(uri,"",deduplicate=true).also { r ->
                                check(store.heads.value.any { it.revision==r.revision && !it.deleted } && store.file(r)!=null) { "收藏保存校验失败" }
                            }
                        }.onSuccess{imported.add(it);saved++}.onFailure{failed++}
                    }
                    if(uris.isEmpty()) {
                        val text=intent.getCharSequenceExtra(Intent.EXTRA_TEXT)?.toString().orEmpty()
                        require(text.isNotBlank()){ "未收到可读取的附件或文字，请从原应用的系统分享菜单重试" }
                        imported.add(store.save("text",intent.getStringExtra(Intent.EXTRA_SUBJECT)?.take(200)?.ifBlank{null}?:text.take(40),"",text))
                        saved++
                    }
                }
                savedItems.value=imported.toList()
                status.value=when { saved==0 -> "没有收藏成功：$failed 项附件无法读取，请先在原应用下载完成，再使用分享或更多打开方式重试。"
                    failed==0 -> "已收藏到本机 $saved 项"
                    else -> "已收藏到本机 $saved 项；$failed 项未能读取，请重新分享失败的项目。" }
                finished.value=true
                if(saved>0) {
                    val provider=com.kingzcheung.xime.cloud.CloudSelection.selected(getApplication())
                    if(!store.prefs.getBoolean("sync",false)||provider==com.kingzcheung.xime.cloud.CloudProvider.NONE) cloudStatus.value="自动同步未开启；本机收藏已保留"
                    else {
                        cloudStatus.value="正在同步到${if(provider==com.kingzcheung.xime.cloud.CloudProvider.BAIDU) "百度网盘" else "WebDAV"}…"
                        val before=store.prefs.getLong("last_sync",0)
                        LibrarySync.sync(store)
                        cloudStatus.value=if(store.prefs.getLong("last_sync",0)>before) store.status.value else "云端同步未完成；本机收藏已保留，可在资料库点击同步重试"
                        if(store.prefs.getLong("last_sync",0)<=before) LibrarySync.auto(store)
                    }
                }
            } catch(e:Exception) {
                status.value=if(e is IllegalArgumentException)e.message?:"无法收藏" else "未能保存资料，请检查文件权限、大小与可用空间后重试"
                finished.value=true
            } finally { importGate.unlock() }
        }
    }
}
