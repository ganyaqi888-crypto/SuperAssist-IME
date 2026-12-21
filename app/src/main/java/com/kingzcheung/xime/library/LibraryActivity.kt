package com.kingzcheung.xime.library

import com.kingzcheung.xime.cloud.*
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
    private data class Route(val clipboard:Boolean=false,val cloud:Boolean=false,val revision:String?=null,val generation:Long=0,val previewRevision:String?=null)
    private var routeState by mutableStateOf(Route())
    private fun acceptRoute(intent:Intent) {
        routeState=Route(intent.getBooleanExtra("clipboard",false),intent.getBooleanExtra("cloud",false),intent.getStringExtra("edit_revision"),routeState.generation+1,intent.getStringExtra("preview_revision"))
    }
    override fun onNewIntent(intent: Intent) {
        super.onNewIntent(intent)
        setIntent(intent)
        acceptRoute(intent)
    }
    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        acceptRoute(intent)
        setContent {
            val route=routeState
            key(route.generation) { XimeTheme { Surface(Modifier.fillMaxSize()) {
                val store by produceState<LibraryStore?>(null,route.clipboard) {
                    value=withContext(Dispatchers.IO) { if(route.clipboard) LibraryStore.clipboard(this@LibraryActivity) else LibraryStore.get(this@LibraryActivity) }
                }
                if(store==null) Box(Modifier.fillMaxSize(),contentAlignment=androidx.compose.ui.Alignment.Center){CircularProgressIndicator()}
                else LibraryHome(this,route.cloud,route.revision,route.clipboard,store!!,route.previewRevision)
            } } }
        }
    }
    companion object {
        fun open(context:Context,cloud:Boolean=false,editRevision:String?=null,clipboard:Boolean=false,previewRevision:String?=null) { context.startActivity(Intent(context,LibraryActivity::class.java).putExtra("cloud",cloud).putExtra("preview_revision",previewRevision).putExtra("edit_revision",editRevision).putExtra("clipboard",clipboard).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_SINGLE_TOP)) }
    }
}

@Composable
private fun LibraryHome(activity:LibraryActivity,initialCloud:Boolean,editRevision:String?,clipboard:Boolean,store:LibraryStore,previewRevision:String?=null) {
    val scope=rememberCoroutineScope()
    val heads by store.heads.collectAsState()
    val categories=remember(heads) { LibraryGroups.active(heads) }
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
            var unmatched=0
            val requested=category
            try {
                withContext(Dispatchers.IO) { uris.distinct().take(50).forEach {
                    val saved=store.import(it,requested)
                    if(requested.isNotEmpty() && saved.category.isEmpty()) unmatched++
                    done++
                } }
                notice=(if(clipboard) "已保存 $done 个剪贴板附件" else "已收藏 $done 个附件") +
                    (if(unmatched>0) "，其中 $unmatched 个类型或分类不匹配，已放入未分类" else "")
                LibrarySync.auto(store)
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
            Text(if(cloud) "云端与存储" else if(clipboard) "剪贴板附件" else "常用资料库",Modifier.padding(top=12.dp),style=MaterialTheme.typography.titleLarge)
            if(!cloud) TextButton(onClick={cloud=true}) {Text("设置")} else Spacer(Modifier.width(64.dp))
        }
        if(cloud) CloudSettings(activity,store) else {
            Row(Modifier.fillMaxWidth(),horizontalArrangement=Arrangement.SpaceBetween) {
                TextButton(onClick={categoryManager=true}) { Text("管理分类") }
                if(!clipboard) TextButton(onClick={activity.startActivity(Intent(activity,MemoActivity::class.java))}) { Text("记事本") }
                TextButton(onClick={LibraryActivity.open(activity,clipboard=!clipboard)}) { Text(if(clipboard) "长期收藏" else "剪贴板附件") }
                if(importing) Text("正在保存附件…",Modifier.padding(12.dp))
            }
            if(notice.isNotBlank()) Text(notice,style=MaterialTheme.typography.bodySmall)
            LibraryBrowser(suppliedStore=store,initialRevision=previewRevision,onEdit={edit=it;editKind=it.kind;editor=true},onNew={add=true},onCloud={cloud=true})
        }
    }
    if(add) AlertDialog(onDismissRequest={add=false},title={Text(if(clipboard) "添加剪贴板附件" else "添加常用资料")},text={Column {
        Text("选择保存分类。图片、视频和文件按实际类型分类，类型不符时保留在未分类。")
        CategoryPicker(categories,category,{category=it})
        TextButton(onClick={add=false;edit=null;editKind="text";editor=true}) {Text("写一条文字回复")}
        TextButton(enabled=!importing,onClick={add=false;mediaChoice="image/*"}) {Text(if(clipboard) "添加图片" else "收藏图片")}
        TextButton(enabled=!importing,onClick={add=false;mediaChoice="video/*"}) {Text(if(clipboard) "添加视频" else "收藏视频")}
        TextButton(enabled=!importing,onClick={add=false;picker.launch(arrayOf("*/*"))}) {Text(if(clipboard) "添加文件（PDF、表格等）" else "收藏文件（PDF、表格等）")}
        Text("单个附件最多 512 MB；导入后保存独立副本。",style=MaterialTheme.typography.bodySmall)
    }},confirmButton={TextButton(onClick={add=false}){Text("取消")}})
    if(categoryManager) AlertDialog(onDismissRequest={categoryManager=false},title={Text("管理分类")},text={Column(Modifier.heightIn(max=350.dp).verticalScroll(rememberScrollState())) {
        categories.forEach { c -> TextButton(onClick={categoryManager=false;edit=c;editKind="category";editor=true}) {Text(groupLabel(c))} }
        TextButton(onClick={categoryManager=false;edit=null;editKind="category";editor=true}) {Text("＋ 新建分类")}
    }},confirmButton={TextButton(onClick={categoryManager=false}){Text("完成")}})
    if(editor) LibraryEditor(store,edit,editKind,category,categories,onDone={editor=false;LibrarySync.auto(store)})
}

@Composable
private fun LibraryEditor(store:LibraryStore,old:LibraryRecord?,kind:String,initialCategory:String,categories:List<LibraryRecord>,onDone:()->Unit) {
    var title by remember { mutableStateOf(old?.title ?: "") }; var body by remember { mutableStateOf(old?.text ?: "") }
    var category by remember { mutableStateOf(LibraryGroups.initial(categories,kind,initialCategory,old)) }; var error by remember { mutableStateOf("") }
    var type by remember { mutableStateOf(old?.let(LibraryGroups::scope) ?: "text") }
    var confirmDelete by remember { mutableStateOf(false) }; var saving by remember { mutableStateOf(false) }; val scope=rememberCoroutineScope()
    fun save(deleted:Boolean) { scope.launch { saving=true
        val content=if(kind=="category") old?.text ?: LibraryGroups.marker(type) else body
        runCatching { withContext(Dispatchers.IO) {store.save(kind,title,if(kind=="category") "" else category,content,old,deleted)} }
            .onSuccess {onDone()}.onFailure{error=it.message.orEmpty()};saving=false
    } }
    AlertDialog(onDismissRequest={if(!saving)onDone()},title={Text(if(kind=="category") "编辑分类" else "编辑资料")},text={Column(Modifier.heightIn(max=420.dp).verticalScroll(rememberScrollState())) {
        OutlinedTextField(value=title,onValueChange={title=it.take(200)},label={Text(if(kind=="category") "分类名称" else "资料标题")},singleLine=true)
        if(kind!="category") {
            if(category.isNotEmpty() && categories.none { it.id==category })
                Text("原分类暂不可用。保存时会保留关联，也可手动选择其他分类。",style=MaterialTheme.typography.bodySmall)
            CategoryPicker(categories.filter{LibraryGroups.scope(it)==kind || it.id==old?.category},category,{category=it})
        }
        else if(old==null) {
            Text("分类类型",style=MaterialTheme.typography.labelMedium)
            LibraryGroups.types.chunked(2).forEach { pair ->
                Row(horizontalArrangement=Arrangement.spacedBy(12.dp)) {
                    pair.forEach { k -> FilterChip(selected=type==k,onClick={type=k},label={Text(kindLabels.getValue(k))}) }
                }
            }
        } else Text("分类类型 · ${kindLabels[type]}")
        if(kind=="text") OutlinedTextField(value=body,onValueChange={body=it.take(32000)},label={Text("回复内容")},minLines=3,maxLines=9)
        if(old!=null) TextButton(enabled=!saving,onClick={confirmDelete=true}) {Text("删除这条${if(kind=="category")"分类" else "资料"}",color=MaterialTheme.colorScheme.error)}
        if(error.isNotEmpty()) Text(error,color=MaterialTheme.colorScheme.error)
    }},confirmButton={TextButton(enabled=!saving&&title.isNotBlank()&&(kind!="text"||body.isNotBlank()),onClick={save(false)}){Text("保存")}},dismissButton={TextButton(onClick=onDone){Text("取消")}})
    if(confirmDelete) AlertDialog(onDismissRequest={confirmDelete=false},title={Text("确认删除？")},text={Text(if(kind=="category") "分类删除后，里面的资料仍保留并归入未分类。开启同步后，删除会同步到其他手机。" else "这条资料将从列表移除，删除记录会同步到其他手机。云端附件暂时保留，避免误删其他版本。")},confirmButton={TextButton(enabled=!saving,onClick={confirmDelete=false;save(true)}){Text("删除")}},dismissButton={TextButton(onClick={confirmDelete=false}){Text("取消")}})
}

@Composable
private fun ColumnScope.CloudSettings(context:Context,store:LibraryStore,previewRevision:String?=null) {
    var provider by remember { mutableStateOf(CloudSelection.selected(context)) }
    var accountLabel by remember { mutableStateOf(BaiduAccount.label(context)) }
    var checkingConnection by remember { mutableStateOf(false) }
    var preparingAuthorization by remember { mutableStateOf(false) }
    var connectionMessage by remember { mutableStateOf("") }
    val scope = rememberCoroutineScope()
    val authorization = rememberLauncherForActivityResult(ActivityResultContracts.StartActivityForResult()) { result ->
        val code = result.data?.getStringExtra(BaiduAuthActivity.CODE_EXTRA)
        val state = result.data?.getStringExtra(BaiduAuthActivity.STATE_EXTRA)
        if (result.resultCode == android.app.Activity.RESULT_OK && !code.isNullOrBlank() && !state.isNullOrBlank()) {
            scope.launch {
                preparingAuthorization = true
                val accepted = runCatching { withContext(Dispatchers.IO) { BaiduAccount.acceptCode(context, code, state) } }
                accountLabel = BaiduAccount.label(context)
                preparingAuthorization = false
                android.widget.Toast.makeText(context, if (accepted.isSuccess) "百度网盘已授权，请开启所需同步" else "账号验证未完成，请检查网络后重新授权", android.widget.Toast.LENGTH_LONG).show()
            }
        }
    }
    val config=remember {WebDav.config(context)}
    var url by remember {mutableStateOf(config.url.ifBlank{"https://dav.jianguoyun.com/dav/"})}
    var user by remember {mutableStateOf(config.user)}; var password by remember {mutableStateOf(config.password)}
    var folder by remember {mutableStateOf(config.folder.ifBlank{"CyIME"})}
    var enabled by remember {mutableStateOf(store.prefs.getBoolean("sync",false))}
    var capture by remember {mutableStateOf(store.prefs.getBoolean("capture",false))}
    var retention by remember {mutableIntStateOf(store.prefs.getInt("retention_days",0))}
    var auto by remember {mutableStateOf(store.prefs.getBoolean("auto_download",true))}
    var message by remember {mutableStateOf("")}; var clear by remember {mutableStateOf(false)}
    val status by store.status.collectAsState(); val busy by store.busy.collectAsState()
    Column(Modifier.weight(1f).verticalScroll(rememberScrollState()),verticalArrangement=Arrangement.spacedBy(10.dp)) {
        if(store.clipboard) Text("这里的图片、视频、文件与长期收藏分开保存。打开详情可收藏到资料库。", style=MaterialTheme.typography.bodySmall)
        Text("同步网盘", style=MaterialTheme.typography.titleMedium)
        CloudProvider.entries.forEach { choice ->
            Row(verticalAlignment=androidx.compose.ui.Alignment.CenterVertically) {
                RadioButton(selected=provider==choice, enabled=!busy, onClick={
                    CloudSelection.select(context,choice); provider=choice; enabled=false; message="已切换；请开启需要的同步"
                })
                Text(if(choice==CloudProvider.BAIDU) "百度网盘（推荐）" else choice.label)
            }
        }
        Text("只访问当前选择的网盘；连接失败不会使用备用盘。切换后需重新开启自动同步。",style=MaterialTheme.typography.bodySmall)
        if(provider==CloudProvider.BAIDU) {
            Text(accountLabel)
            Text("账号校验码："+BaiduAccount.identityCheck(context),style=MaterialTheme.typography.bodySmall)
            Text(BaiduAccount.expiryLabel(context), style=MaterialTheme.typography.bodySmall)
            Button(enabled=!checkingConnection && BaiduAccount.configured(context), onClick={
                checkingConnection=true; connectionMessage="正在检查百度网盘连接…"
                scope.launch {
                    connectionMessage=try { withContext(Dispatchers.IO) { BaiduAccount.testConnection(context) } }
                        catch (_: Exception) { "连接未通过，请检查网络和授权状态；不会切换到坚果云" }
                    checkingConnection=false
                }
            }) { Text(if(checkingConnection) "检查中…" else "测试连接") }
            if(connectionMessage.isNotBlank()) Text(connectionMessage,style=MaterialTheme.typography.bodySmall)
            Text("设置备份：apps/超级助手输入法/backups\n当前资料：apps/超级助手输入法/${store.cloudRoot}\n在百度网盘文件中查找「超级助手输入法」；首次成功上传后才会创建对应目录。",style=MaterialTheme.typography.bodySmall)
            Button(enabled=!preparingAuthorization,onClick={
                preparingAuthorization=true
                scope.launch {
                    try {
                        val auth=withContext(Dispatchers.IO) { BaiduAccount.prepareAuthorization(context) }
                        if(CloudSelection.selected(context)==CloudProvider.BAIDU) authorization.launch(
                            Intent(context,BaiduAuthActivity::class.java).putExtra(BaiduAuthActivity.URL_EXTRA,auth.url)
                                .putExtra(BaiduAuthActivity.STATE_EXTRA,auth.state))
                    } catch (_: Exception) { connectionMessage="无法打开授权服务，请检查网络后重试；现有账号保持不变" }
                    finally { preparingAuthorization=false }
                }
            }) {Text(if(preparingAuthorization) "正在处理授权…" else "登录 / 开启自动续期")}
            Text("资料保存在百度网盘「我的应用数据 / 超级助手输入法」。开启自动续期后通常无需重复登录；撤销授权、账号风控等情况仍需重新授权。两台手机请使用同一百度账号。",style=MaterialTheme.typography.bodySmall)
        }
        if(provider==CloudProvider.WEBDAV) {
            Text("坚果云仅在这里明确选中后使用。",style=MaterialTheme.typography.bodySmall)
            OutlinedTextField(url,{url=it},label={Text("WebDAV 地址")},singleLine=true,modifier=Modifier.fillMaxWidth())
            OutlinedTextField(user,{user=it},label={Text("账号 / 登录邮箱")},singleLine=true,modifier=Modifier.fillMaxWidth())
            OutlinedTextField(password,{password=it},label={Text("第三方应用密码")},visualTransformation=PasswordVisualTransformation(),singleLine=true,modifier=Modifier.fillMaxWidth())
            OutlinedTextField(folder,{folder=it},label={Text("网盘文件夹（两台保持相同）")},singleLine=true,modifier=Modifier.fillMaxWidth())
        }
        if(!store.clipboard) {
            var selectedSpace by remember(store){mutableStateOf(store.space)}
            Text("资料库编号：手机和电脑填写相同编号可访问同一资料库。默认编号 main。归档后旧库仍可用原编号打开，内容不会删除。",style=MaterialTheme.typography.bodySmall)
            OutlinedTextField(selectedSpace,{selectedSpace=it.take(36)},keyboardOptions=androidx.compose.foundation.text.KeyboardOptions(keyboardType=androidx.compose.ui.text.input.KeyboardType.Ascii,autoCorrectEnabled=false),label={Text("资料库编号")},singleLine=true,modifier=Modifier.fillMaxWidth())
            TextButton(enabled=!busy,onClick={selectedSpace=java.util.UUID.randomUUID().toString();message="准备新资料库；旧库编号 ${store.space} 保留。点击切换后，再开启新库同步。"}){Text("归档当前库，准备新资料库")}
            TextButton(enabled=!busy,onClick={val selected=selectedSpace.trim().lowercase();if(selected!="main"&&!LibraryRecord.uuid.matches(selected))message="请输入 main 或完整资料库编号" else {
                LibraryStore.selectSpace(context,selected);(context as? android.app.Activity)?.recreate()
            }}){Text("切换资料库（旧资料保留）")}
            var copying by remember { mutableStateOf(false) }
            Button(enabled=!busy&&!copying&&provider==CloudProvider.BAIDU,onClick={
                val destination=selectedSpace.trim().lowercase()
                if(destination==store.space||destination=="main"||!LibraryRecord.uuid.matches(destination)) message="请先准备一个不同的新资料库编号，再复制；旧库将完整保留"
                else if(!BaiduAccount.configured(context)) message="请先登录百度网盘"
                else { copying=true;message="正在复制收藏和附件，完成后才切换；旧资料保留…"
                    scope.launch {
                        try {
                            val identity=BaiduAccount.identity(context)
                            val target=withContext(Dispatchers.IO + com.kingzcheung.xime.cloud.SyncCancellation()) { store.copyFavoritesToSpace(destination) }
                            check(CloudSelection.selected(context)==CloudProvider.BAIDU && BaiduAccount.identity(context)==identity) { "账号已变化，新库副本已保留但尚未切换" }
                            check(LibraryStore.get(context)===store) { "当前资料库已变化，新库副本已保留但尚未切换" }
                            LibraryStore.selectSpace(context,destination)
                            target.prefs.edit().putBoolean("sync",true).apply()
                            LibrarySync.auto(target)
                            (context as? android.app.Activity)?.recreate()
                        } catch(e:Exception) {message="复制未完成：${e.message?.take(180)}。旧库仍保留"}
                        finally {copying=false}
                    }
                }
            }) {Text(if(copying) "正在复制…" else "复制当前收藏到此新库（旧库保留）")}
            val localSpaces by produceState<List<String>>(listOf("main")){value=withContext(Dispatchers.IO){LibraryStore.spaces(context)}}
            Text("本机已有库："+localSpaces.joinToString("、"),style=MaterialTheme.typography.bodySmall)
        }
        Row { Switch(enabled,{enabled=it},enabled=provider!=CloudProvider.NONE);Text(if(store.clipboard) "开启剪贴板附件同步" else "开启资料库自动同步",Modifier.padding(12.dp)) }
        if(store.clipboard) {
            Text("剪贴板附件保留期限",style=MaterialTheme.typography.titleMedium)
            ClipboardArchivePolicy.choices.forEach { days ->
                Row(verticalAlignment=androidx.compose.ui.Alignment.CenterVertically) {
                    RadioButton(selected=retention==days,onClick={retention=days})
                    Text(if(days==0) "不过期（默认）" else "$days 天")
                }
            }
            Text("保存并同步时清理超过期限且已上传的附件；本机离线保留的过期附件会转存为长期收藏；原有收藏和相册原图不受影响。删除标记用于防止离线设备重新传回旧记录。",style=MaterialTheme.typography.bodySmall)
            Row { Switch(capture,{capture=it});Text("保存新复制的图片、视频和文件",Modifier.padding(12.dp)) }
            val imageAccess = com.kingzcheung.xime.clipboard.ClipboardImages.getInstance(context)
            if (imageAccess.hasFullPhotoAccess() && !imageAccess.recentScreenshotsEnabled()) {
                Text("原剪贴板设置中的「最近截图」已关闭，因此不会自动采集新截图；直接复制的附件仍可保存。",color=MaterialTheme.colorScheme.error)
                TextButton(onClick={imageAccess.enableRecentScreenshots(true);message="已开启最近截图"}) { Text("开启最近截图") }
            }
            if (!imageAccess.hasFullPhotoAccess()) {
                Text("截图权限不足：仅选中的照片不能自动接收以后新截的图。请在系统权限中允许所有照片。",color=MaterialTheme.colorScheme.error)
                TextButton(onClick={context.startActivity(Intent(android.provider.Settings.ACTION_APPLICATION_DETAILS_SETTINGS,android.net.Uri.parse("package:${context.packageName}")))}) { Text("设置截图访问权限") }
            }
            Text("仅接收系统允许读取的附件；启用最近截图并授权相册后，也保存开启此项之后的新截图。无痕和敏感内容不进入附件区。开启上方同步后才跨设备传输。",style=MaterialTheme.typography.bodySmall)
        }
        if(store.clipboard) Text("附件同步独立于原文字同步开关。同一局域网自动直传 100 MB 内的图片、视频和文件；不同网络走网盘。网盘自动下载开关不限制局域网接收。关闭附件同步会暂停两种通道。")
        Row { Switch(auto,{auto=it});Text("网盘自动下载图片和小文件（20 MB 内）",Modifier.padding(12.dp)) }
        Button(enabled=!busy,onClick={
            if(provider!=CloudSelection.selected(context)) message="网盘选择已变化，请重新打开设置"
            else if(provider==CloudProvider.WEBDAV && !url.trim().startsWith("https://")) message="请使用 HTTPS 地址"
            else if(provider==CloudProvider.BAIDU && enabled && !BaiduAccount.configured(context)) message="请先登录百度网盘"
            else {
                if(provider==CloudProvider.WEBDAV) WebDav.save(context,WebDav.Config(url.trim(),user.trim(),password,folder.trim()))
                if(store.clipboard && capture && !store.prefs.getBoolean("capture",false)) store.prefs.edit().putLong("capture_since",System.currentTimeMillis()).apply()
                store.prefs.edit().putBoolean("sync",enabled && provider!=CloudProvider.NONE).putBoolean("auto_download",auto).putBoolean("capture",capture).putInt("retention_days",retention).apply()
                message="已保存";if(enabled && provider!=CloudProvider.NONE)scope.launch{LibrarySync.sync(store)}
            }
        },modifier=Modifier.fillMaxWidth()) {Text(if(enabled) "保存并同步" else "保存")}
        Text(status); if(message.isNotBlank()) Text(message)
        HorizontalDivider()
        Text("本机存储",style=MaterialTheme.typography.titleMedium)
        Text(store.attachmentDir.absolutePath,style=MaterialTheme.typography.bodySmall)
        Text("文字与分类长期保存在应用私有目录；附件保存在上面的专用文件夹。网盘视频默认按需下载，局域网共享剪贴板会自动直传 100 MB 内视频；可在详情中开启离线保留。卸载应用会移除本机数据；换手机后连接同一网盘重新同步。",style=MaterialTheme.typography.bodySmall)
        TextButton(enabled=!busy && provider==CloudProvider.WEBDAV,onClick={clear=true}) {Text("清理已同步的本机附件副本")}
        Text("只清理已上传且未勾选离线保留的副本，不删除云端资料或待上传附件。",style=MaterialTheme.typography.bodySmall)
        HorizontalDivider()
        com.kingzcheung.xime.ui.settings.PersonalSettingsBackupSection()
        TextButton(onClick={context.startActivity(Intent(context,com.kingzcheung.xime.MainActivity::class.java).putExtra("open_fragment","backup").addFlags(Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_CLEAR_TOP))}) {Text("打开输入法备份与恢复")}
    }
    if(clear) AlertDialog(onDismissRequest={clear=false},title={Text("清理本机副本？")},text={Text("云端资料保留，下次使用需要重新下载。尚未上传的附件与离线保留项不会被清理。")},confirmButton={TextButton(onClick={clear=false;scope.launch { message="已清理 ${withContext(Dispatchers.IO){store.clearDownloaded()}} 个副本" }}){Text("清理")}},dismissButton={TextButton(onClick={clear=false}){Text("取消")}})
}

