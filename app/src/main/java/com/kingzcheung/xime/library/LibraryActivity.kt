package com.kingzcheung.xime.library

import android.content.Context
import android.content.Intent
import android.net.Uri
import android.os.Bundle
import androidx.activity.ComponentActivity
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.compose.setContent
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Modifier
import androidx.compose.ui.text.input.PasswordVisualTransformation
import androidx.compose.ui.unit.dp
import com.kingzcheung.xime.ui.theme.XimeTheme
import com.kingzcheung.xime.webdav.WebDav
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

class LibraryActivity : ComponentActivity() {
    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        setContent { XimeTheme { Surface(Modifier.fillMaxSize()) { LibraryHome(this,intent.getBooleanExtra("cloud",false),intent.getStringExtra("edit_revision")) } } }
    }
    companion object {
        fun open(context:Context,cloud:Boolean=false,editRevision:String?=null) { context.startActivity(Intent(context,LibraryActivity::class.java).putExtra("cloud",cloud).putExtra("edit_revision",editRevision).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)) }
    }
}

@Composable
private fun LibraryHome(activity:LibraryActivity,initialCloud:Boolean,editRevision:String?) {
    val store=remember { LibraryStore.get(activity) }; val scope=rememberCoroutineScope()
    val heads by store.heads.collectAsState()
    val categories=heads.filter{it.kind=="category"&&!it.deleted}.distinctBy{it.id}.sortedBy{it.title}
    var cloud by remember { mutableStateOf(initialCloud) }; var add by remember { mutableStateOf(false) }
    val initialEdit=remember{store.heads.value.firstOrNull{it.revision==editRevision&&!it.deleted}}
    var edit by remember { mutableStateOf(initialEdit) }; var editor by remember { mutableStateOf(initialEdit!=null) }
    var editKind by remember { mutableStateOf(initialEdit?.kind?:"text") }; var category by remember { mutableStateOf("") }
    var categoryManager by remember { mutableStateOf(false) }; var notice by remember { mutableStateOf("") }
    var importing by remember { mutableStateOf(false) }
    fun importSelection(uris:List<Uri>) {
        if(uris.isNotEmpty()) scope.launch {
            importing=true
            var done=0
            try {
                withContext(Dispatchers.IO) { uris.distinct().take(50).forEach { store.import(it,category); done++ } }
                notice="已收藏 $done 个附件"; LibrarySync.auto(activity)
            } catch(e:Exception) { notice="已保存 $done 个；${e.message}" } finally { importing=false }
        }
    }
    val picker=rememberLauncherForActivityResult(ActivityResultContracts.OpenMultipleDocuments(),::importSelection)
    val photoPicker=rememberLauncherForActivityResult(ActivityResultContracts.PickMultipleVisualMedia(50),::importSelection)
    val galleryPicker=rememberLauncherForActivityResult(ActivityResultContracts.StartActivityForResult()) { result ->
        if(result.resultCode==android.app.Activity.RESULT_OK) result.data?.let { data ->
            importSelection((listOfNotNull(data.data)+buildList {data.clipData?.let {c->for(i in 0 until c.itemCount)c.getItemAt(i).uri?.let{add(it)}}}).distinct())
        }
    }
    var mediaChoice by remember{mutableStateOf("")}
    fun chooseGallery(mime:String) {
        val pick=Intent(Intent.ACTION_PICK).setType(mime).putExtra(Intent.EXTRA_ALLOW_MULTIPLE,true).addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION)
        runCatching{galleryPicker.launch(Intent.createChooser(pick,"选择相册应用"))}.onFailure{notice="没有可用相册，请使用系统相册或文件选择"}
    }
    if(mediaChoice.isNotEmpty()) AlertDialog(onDismissRequest={mediaChoice=""},title={Text("从哪里选择" )},text={Column {
        TextButton(onClick={val mime=mediaChoice;mediaChoice="";chooseGallery(mime)}){Text("选择相册应用")}
        TextButton(onClick={val mime=mediaChoice;mediaChoice="";photoPicker.launch(androidx.activity.result.PickVisualMediaRequest(if(mime=="image/*")ActivityResultContracts.PickVisualMedia.ImageOnly else ActivityResultContracts.PickVisualMedia.VideoOnly))}){Text("系统相册 · 照片网格")}
        TextButton(onClick={val mime=mediaChoice;mediaChoice="";picker.launch(arrayOf(mime))}){Text("文件管理")}
    }},confirmButton={TextButton(onClick={mediaChoice=""}){Text("取消")}})
    Column(Modifier.fillMaxSize().systemBarsPadding().imePadding().padding(16.dp)) {
        Row(Modifier.fillMaxWidth(),horizontalArrangement=Arrangement.SpaceBetween) {
            TextButton(onClick={if(cloud) cloud=false else activity.finish()}) {Text("返回")}
            Text(if(cloud) "云端与存储" else "常用资料库",Modifier.padding(top=12.dp),style=MaterialTheme.typography.titleLarge)
            if(!cloud) TextButton(onClick={cloud=true}) {Text("设置")} else Spacer(Modifier.width(64.dp))
        }
        if(cloud) CloudSettings(activity,store) else {
            Row(Modifier.fillMaxWidth(),horizontalArrangement=Arrangement.SpaceBetween) {
                TextButton(onClick={categoryManager=true}) { Text("管理分类") }
                if(importing) Text("正在保存附件…",Modifier.padding(12.dp))
            }
            if(notice.isNotBlank()) Text(notice,style=MaterialTheme.typography.bodySmall)
            LibraryBrowser(onEdit={edit=it;editKind=it.kind;editor=true},onNew={add=true},onCloud={cloud=true})
        }
    }
    if(add) AlertDialog(onDismissRequest={add=false},title={Text("添加常用资料")},text={Column {
        Text("选择保存分类")
        CategoryPicker(categories,category,{category=it})
        TextButton(onClick={add=false;edit=null;editKind="text";editor=true}) {Text("写一条文字回复")}
        TextButton(enabled=!importing,onClick={add=false;mediaChoice="image/*"}) {Text("收藏图片")}
        TextButton(enabled=!importing,onClick={add=false;mediaChoice="video/*"}) {Text("收藏视频")}
        TextButton(enabled=!importing,onClick={add=false;picker.launch(arrayOf("*/*"))}) {Text("收藏文件（PDF、表格等）")}
        Text("单个附件最多 512 MB；导入后保存独立副本。",style=MaterialTheme.typography.bodySmall)
    }},confirmButton={TextButton(onClick={add=false}){Text("取消")}})
    if(categoryManager) AlertDialog(onDismissRequest={categoryManager=false},title={Text("管理分类")},text={Column(Modifier.heightIn(max=350.dp).verticalScroll(rememberScrollState())) {
        categories.forEach { c -> TextButton(onClick={categoryManager=false;edit=c;editKind="category";editor=true}) {Text(c.title)} }
        TextButton(onClick={categoryManager=false;edit=null;editKind="category";editor=true}) {Text("＋ 新建分类")}
    }},confirmButton={TextButton(onClick={categoryManager=false}){Text("完成")}})
    if(editor) LibraryEditor(store,edit,editKind,category,categories,onDone={editor=false;LibrarySync.auto(activity)})
}

@Composable
private fun LibraryEditor(store:LibraryStore,old:LibraryRecord?,kind:String,initialCategory:String,categories:List<LibraryRecord>,onDone:()->Unit) {
    var title by remember { mutableStateOf(old?.title ?: "") }; var body by remember { mutableStateOf(old?.text ?: "") }
    var category by remember { mutableStateOf(old?.category ?: initialCategory) }; var error by remember { mutableStateOf("") }
    var confirmDelete by remember { mutableStateOf(false) }; var saving by remember { mutableStateOf(false) }; val scope=rememberCoroutineScope()
    fun save(deleted:Boolean) { scope.launch { saving=true
        runCatching { withContext(Dispatchers.IO) {store.save(kind,title,if(kind=="category") "" else category,body,old,deleted)} }
            .onSuccess {onDone()}.onFailure{error=it.message.orEmpty()};saving=false
    } }
    AlertDialog(onDismissRequest={if(!saving)onDone()},title={Text(if(kind=="category") "编辑分类" else "编辑资料")},text={Column(Modifier.heightIn(max=420.dp).verticalScroll(rememberScrollState())) {
        OutlinedTextField(value=title,onValueChange={title=it.take(200)},label={Text(if(kind=="category") "分类名称" else "资料标题")},singleLine=true)
        if(kind!="category") CategoryPicker(categories,category,{category=it})
        if(kind=="text") OutlinedTextField(value=body,onValueChange={body=it.take(32000)},label={Text("回复内容")},minLines=3,maxLines=9)
        if(old!=null) TextButton(enabled=!saving,onClick={confirmDelete=true}) {Text("删除这条${if(kind=="category")"分类" else "资料"}",color=MaterialTheme.colorScheme.error)}
        if(error.isNotEmpty()) Text(error,color=MaterialTheme.colorScheme.error)
    }},confirmButton={TextButton(enabled=!saving&&title.isNotBlank()&&(kind!="text"||body.isNotBlank()),onClick={save(false)}){Text("保存")}},dismissButton={TextButton(onClick=onDone){Text("取消")}})
    if(confirmDelete) AlertDialog(onDismissRequest={confirmDelete=false},title={Text("确认删除？")},text={Text(if(kind=="category") "分类删除后，里面的资料仍保留并归入未分类。开启同步后，删除会同步到其他手机。" else "这条资料将从列表移除，删除记录会同步到其他手机。云端附件暂时保留，避免误删其他版本。")},confirmButton={TextButton(enabled=!saving,onClick={confirmDelete=false;save(true)}){Text("删除")}},dismissButton={TextButton(onClick={confirmDelete=false}){Text("取消")}})
}

@Composable
private fun ColumnScope.CloudSettings(context:Context,store:LibraryStore) {
    val config=remember {WebDav.config(context)}
    var url by remember {mutableStateOf(config.url.ifBlank{"https://dav.jianguoyun.com/dav/"})}
    var user by remember {mutableStateOf(config.user)}; var password by remember {mutableStateOf(config.password)}
    var folder by remember {mutableStateOf(config.folder.ifBlank{"CyIME"})}
    var enabled by remember {mutableStateOf(store.prefs.getBoolean("sync",false))}
    var auto by remember {mutableStateOf(store.prefs.getBoolean("auto_download",true))}
    var message by remember {mutableStateOf("")}; var clear by remember {mutableStateOf(false)}
    val status by store.status.collectAsState(); val busy by store.busy.collectAsState(); val scope=rememberCoroutineScope()
    Column(Modifier.weight(1f).verticalScroll(rememberScrollState()),verticalArrangement=Arrangement.spacedBy(10.dp)) {
        Text("坚果云保存云端资料；两台手机使用同一账号和文件夹即可同步。内容存放在你的网盘账号内，通过 HTTPS 传输。",style=MaterialTheme.typography.bodyMedium)
        OutlinedTextField(url,{url=it},label={Text("WebDAV 地址")},singleLine=true,modifier=Modifier.fillMaxWidth())
        OutlinedTextField(user,{user=it},label={Text("账号 / 登录邮箱")},singleLine=true,modifier=Modifier.fillMaxWidth())
        OutlinedTextField(password,{password=it},label={Text("第三方应用密码")},visualTransformation=PasswordVisualTransformation(),singleLine=true,modifier=Modifier.fillMaxWidth())
        OutlinedTextField(folder,{folder=it},label={Text("网盘文件夹（两台保持相同）")},singleLine=true,modifier=Modifier.fillMaxWidth())
        Row { Switch(enabled,{enabled=it});Text("开启资料库自动同步",Modifier.padding(12.dp)) }
        Row { Switch(auto,{auto=it});Text("自动下载图片和小文件（20 MB 内）",Modifier.padding(12.dp)) }
        Button(enabled=!busy,onClick={
            if(!url.trim().startsWith("https://")) message="请使用 HTTPS 地址" else {
                WebDav.save(context,WebDav.Config(url.trim(),user.trim(),password,folder.trim()))
                store.prefs.edit().putBoolean("sync",enabled).putBoolean("auto_download",auto).apply()
                message="已保存";if(enabled)scope.launch{LibrarySync.sync(store)}
            }
        },modifier=Modifier.fillMaxWidth()) {Text("保存并同步")}
        Text(status); if(message.isNotBlank()) Text(message)
        HorizontalDivider()
        Text("本机存储",style=MaterialTheme.typography.titleMedium)
        Text(store.attachmentDir.absolutePath,style=MaterialTheme.typography.bodySmall)
        Text("文字与分类长期保存在应用私有目录；附件保存在上面的专用文件夹。视频默认按需下载，可在详情中开启离线保留。卸载应用会移除本机数据；换手机后连接同一网盘重新同步。",style=MaterialTheme.typography.bodySmall)
        TextButton(enabled=!busy,onClick={clear=true}) {Text("清理已同步的本机附件副本")}
        Text("只清理已上传且未勾选离线保留的副本，不删除云端资料或待上传附件。",style=MaterialTheme.typography.bodySmall)
        HorizontalDivider()
        com.kingzcheung.xime.ui.settings.PersonalSettingsBackupSection()
        TextButton(onClick={context.startActivity(Intent(context,com.kingzcheung.xime.MainActivity::class.java).putExtra("open_fragment","backup").addFlags(Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_CLEAR_TOP))}) {Text("打开输入法备份与恢复")}
    }
    if(clear) AlertDialog(onDismissRequest={clear=false},title={Text("清理本机副本？")},text={Text("云端资料保留，下次使用需要重新下载。尚未上传的附件与离线保留项不会被清理。")},confirmButton={TextButton(onClick={clear=false;scope.launch { message="已清理 ${withContext(Dispatchers.IO){store.clearDownloaded()}} 个副本" }}){Text("清理")}},dismissButton={TextButton(onClick={clear=false}){Text("取消")}})
}
