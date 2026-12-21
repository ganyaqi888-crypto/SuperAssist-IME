package com.kingzcheung.xime.ui.settings

import androidx.compose.foundation.layout.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.unit.dp
import com.kingzcheung.xime.settings.PersonalSettingsBackup
import com.kingzcheung.xime.settings.ProfileVault
import com.kingzcheung.xime.settings.PortableAssistant
import androidx.compose.ui.window.DialogProperties
import androidx.compose.ui.window.SecureFlagPolicy
import com.kingzcheung.xime.settings.AutomaticSettingsBackup
import com.kingzcheung.xime.settings.ModelRestore
import com.kingzcheung.xime.model.ModelManager
import com.kingzcheung.xime.webdav.WebDavBackup
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import java.text.SimpleDateFormat
import java.util.Date

@Composable
fun PersonalSettingsBackupSection() {
    val context=LocalContext.current; val scope=rememberCoroutineScope()
    var busy by remember { mutableStateOf(false) }
    var message by remember { mutableStateOf("") }
    var entries by remember { mutableStateOf<List<WebDavBackup.Entry>?>(null) }
    var selected by remember { mutableStateOf<WebDavBackup.Entry?>(null) }
    var includePrompts by remember { mutableStateOf(false) }
    var secure by remember { mutableStateOf(ProfileVault.enabled(context)) }
    var recovery by remember { mutableStateOf("") }
    var entered by remember { mutableStateOf("") }
    var needCode by remember { mutableStateOf(false) }
    var download by remember { mutableStateOf(true) }
    val modelStatus by ModelRestore.status.collectAsState()
    var undo by remember { mutableStateOf(false) }
    val automatic by AutomaticSettingsBackup.status.collectAsState()
    LaunchedEffect(Unit) { AutomaticSettingsBackup.initialize(context) }
    fun run(block:suspend ()->String) {
        busy=true; message=""
        scope.launch {
            try { message=withContext(Dispatchers.IO){block()} }
            catch(e:Exception) { if(e is kotlinx.coroutines.CancellationException)throw e; message=e.message?:"操作未完成，请重试" }
            finally { secure = ProfileVault.enabled(context); busy=false }
        }
    }
    Column(verticalArrangement=Arrangement.spacedBy(6.dp)) {
        Text("换机与个性化设置",style=MaterialTheme.typography.titleMedium)
        Text("新手机连接同一网盘，选一份设置即可恢复。会先保存本机恢复点。", style=MaterialTheme.typography.bodySmall)
        Text(if (secure) "加密换机已开启" else "加密换机", style = MaterialTheme.typography.titleSmall)
        Text("开启后，本机在此网盘的个性化备份将加密，包含 AI 接口地址、API Key 和模型名称。同账号、同配对组的设备可免输换机码。新设备首次可能需要换机码，请单独保管，勿与备份存放在一起。", style=MaterialTheme.typography.bodySmall)
        if (!secure) {
            OutlinedButton(enabled = !busy, onClick = { run {
                ProfileVault.enable(context)
                AutomaticSettingsBackup.retry(context)
                "已开启，请备份当前设置。"
            } }) { Text("启用加密换机") }
        } else {
            TextButton(enabled = !busy, onClick = { run {
                val code = ProfileVault.format(requireNotNull(ProfileVault.active(context)))
                withContext(Dispatchers.Main) { recovery = code }
                ""
            } }) { Text("查看换机码") }
        }
        Text(PortableAssistant.connectionStatus(context), style=MaterialTheme.typography.bodySmall)
        Row(Modifier.fillMaxWidth(), verticalAlignment = androidx.compose.ui.Alignment.CenterVertically) {
            Column(Modifier.weight(1f)) {
                Text("自动备份个性化设置")
                Text("自动保存布局、主题、语音选择、AI 参数和已安装模型清单。每台手机独立保存，不会覆盖其他设备。",style=MaterialTheme.typography.bodySmall)
            }
            Switch(checked = automatic.enabled, enabled = !busy,
                onCheckedChange = { AutomaticSettingsBackup.setEnabled(context, it) })
        }
        if (automatic.enabled) {
            val progress = when {
                automatic.error.isNotBlank() -> automatic.error
                automatic.pending -> "等待联网备份；连续修改会合并保存"
                automatic.lastSuccess > 0 -> "自动备份于 " + SimpleDateFormat("MM-dd HH:mm").format(Date(automatic.lastSuccess))
                else -> "正在等待首次自动备份"
            }
            Text(progress, style = MaterialTheme.typography.bodySmall)
            if (automatic.error.isNotBlank()) TextButton(onClick = { AutomaticSettingsBackup.retry(context) }) { Text("重试自动备份") }
        }
        Text("手动备份还包含个人词库、学习记录和语音纠错词。模型只记编号和版本，不上传模型文件。",style=MaterialTheme.typography.bodySmall)
        Row(verticalAlignment = androidx.compose.ui.Alignment.CenterVertically) {
            Checkbox(checked = includePrompts, enabled = !busy, onCheckedChange = { includePrompts = it })
            Text(if (secure) "本次加密备份包含 AI 技能和提示词" else "本次备份包含 AI 技能和提示词（未加密，请移除敏感内容）",style=MaterialTheme.typography.bodySmall)
        }
        Button(enabled = !busy, onClick = {
            val prompts = includePrompts
            includePrompts = false
            run {
                check(com.kingzcheung.xime.cloud.CloudBackups.configured(context)) { "请先选择并连接网盘" }
                "已保存并校验：" + PersonalSettingsBackup.upload(context, prompts)
            }
        }){Text("备份当前个性化设置")}
        OutlinedButton(enabled=!busy && !modelStatus.busy,onClick={run {
            check(com.kingzcheung.xime.cloud.CloudBackups.configured(context)){"请先选择并连接网盘"}
            val list=PersonalSettingsBackup.list(context)
            withContext(Dispatchers.Main){entries=list}
            if(list.isEmpty())"还没有个性化设置备份，请先在旧手机备份" else "请选择要复用的版本"
        }}){Text("选择云端设置恢复")}
        Text("普通备份不带 AI 接口和密钥。网盘密码、设备权限、其他插件配置、剪贴板和资料库附件不随个性化设置迁移。",style=MaterialTheme.typography.bodySmall)
        RestoreModelsCard()
        if(PersonalSettingsBackup.rollbackFile(context).exists()) TextButton(enabled=!busy && !modelStatus.busy,onClick={undo=true}){Text("恢复本机上一次恢复前的设置")}
        if(busy) Text("正在处理…",style=MaterialTheme.typography.bodySmall)
        if(message.isNotEmpty()) Text(message,style=MaterialTheme.typography.bodySmall)
    }
    val secureDialog = DialogProperties(securePolicy = SecureFlagPolicy.SecureOn)
    if (recovery.isNotEmpty()) AlertDialog(properties = secureDialog, onDismissRequest = { recovery = "" },
        title = { Text("换机码") }, text = { Column {
            Text("仅在自己的新手机上输入。任何持有码和备份的人都能读取其中的密钥。")
            Text(recovery.chunked(20).joinToString("\n"), style = MaterialTheme.typography.titleMedium)
        } }, confirmButton = { TextButton(onClick = { recovery = "" }) { Text("关闭") } })
    entries?.let { list -> AlertDialog(onDismissRequest={entries=null},title={Text("选择个性化设置")},text={Column(Modifier.heightIn(max=360.dp).verticalScroll(rememberScrollState())) {
        if(list.isEmpty())Text("暂无备份")
        list.forEachIndexed { i,e -> TextButton(onClick={entries=null;download=true;entered="";needCode=false;selected=e}) { Column {
            Text((if(i==0)"最新 · " else "")+PersonalSettingsBackup.displayName(e.name))
            if(e.modifiedAt>0)Text(SimpleDateFormat("yyyy-MM-dd HH:mm").format(Date(e.modifiedAt)),style=MaterialTheme.typography.bodySmall)
        } } }
    }},confirmButton={TextButton(onClick={entries=null}){Text("取消")}}) }
    selected?.let { entry ->
        AlertDialog(properties = if (needCode) secureDialog else DialogProperties(), onDismissRequest = { selected = null; entered = "" }, title = { Text("采用这份设置？") },
            text = { Column(Modifier.verticalScroll(rememberScrollState())) {
                Text(PersonalSettingsBackup.displayName(entry.name))
                Text("加密设置会一并恢复 AI 接口、密钥和模型名。手动备份还可能包含词库和自定义提示词。只采用自己的备份。")
                if (needCode) {
                    Text("请在旧手机查看换机码，在此输入一次。原设置尚未更改。")
                    OutlinedTextField(value = entered, onValueChange = { entered = it.take(48) },
                        label = { Text("换机码") }, singleLine = true,
                        keyboardOptions = androidx.compose.foundation.text.KeyboardOptions(keyboardType = androidx.compose.ui.text.input.KeyboardType.Password),
                        visualTransformation = androidx.compose.ui.text.input.PasswordVisualTransformation())
                }
                Row(verticalAlignment = androidx.compose.ui.Alignment.CenterVertically) {
                    Checkbox(checked = download, onCheckedChange = { download = it })
                    Text("自动补齐缺少的模型")
                }
                Text("保留本机已有模型。原版本下架时尝试当前可用版本，可能消耗较多流量，建议使用 Wi-Fi。也可稍后到「扩展 › 模型」继续。",
                    style = MaterialTheme.typography.bodySmall)
            } },
            confirmButton = { TextButton(enabled = !needCode || runCatching { ProfileVault.parse(entered) }.isSuccess, onClick = {
                selected = null
                val fill = download
                val code = entered
                entered = ""
                run {
                    val bytes = PersonalSettingsBackup.download(context, entry.name)
                    val encrypted = try { PersonalSettingsBackup.restore(context, bytes, code) }
                    catch (_: ProfileVault.CodeNeeded) {
                        withContext(Dispatchers.Main) { needCode = true; selected = entry }
                        return@run "请核对换机码或备份完整性"
                    }
                    if (fill) ModelRestore.start(context)
                    if (encrypted) "加密设置已恢复，AI 连接配置回读一致。" + PortableAssistant.connectionStatus(context)
                    else "普通设置已恢复，保留本机接口和密钥。"
                }
            }) { Text(if (download) "采用并补齐模型" else "只恢复设置") } },
            dismissButton = { TextButton(onClick = { selected = null; entered = "" }) { Text("取消") } })
    }
    if(undo) AlertDialog(onDismissRequest={undo=false},title={Text("恢复本机旧设置？")},text={Text("使用上一次恢复云端设置前保留的本机设置。")},confirmButton={TextButton(onClick={undo=false;run {
        PersonalSettingsBackup.restore(context,PersonalSettingsBackup.rollbackFile(context).readBytes(), undo = true)
        "已恢复本机旧设置"
    }}){Text("恢复")}},dismissButton={TextButton(onClick={undo=false}){Text("取消")}})
}


@Composable
internal fun RestoreModelsCard() {
    val context = LocalContext.current
    val status by ModelRestore.status.collectAsState()
    val installed by ModelManager.installedRevision.collectAsState()
    val remaining by produceState<List<ModelRestore.Item>>(emptyList(), status.revision, installed) {
        value = withContext(Dispatchers.IO) {
            try { ModelRestore.pending(context) }
            catch (e: kotlinx.coroutines.CancellationException) { throw e }
            catch (_: Exception) { listOf(ModelRestore.Item("", "无法读取模型清单，请稍后重试", null)) }
        }
    }
    if (remaining.isEmpty() && !status.busy && status.message.isEmpty()) return
    Card(Modifier.fillMaxWidth()) {
        Column(Modifier.padding(14.dp), verticalArrangement = Arrangement.spacedBy(6.dp)) {
            Text("换机模型清单", style = MaterialTheme.typography.titleMedium)
            if (status.message.isNotEmpty()) Text(status.message, style = MaterialTheme.typography.bodySmall)
            if (remaining.isNotEmpty()) {
                Text(remaining.joinToString("\n") { item ->
                    listOf(item.name, item.version?.size.orEmpty(), item.reason).filter(String::isNotBlank).joinToString(" · ")
                }, style = MaterialTheme.typography.bodySmall)
                if (!status.busy && remaining.any { it.version != null }) {
                    OutlinedButton(onClick = { ModelRestore.start(context) }) { Text("补齐缺少的模型（建议 Wi-Fi）") }
                }
            }
        }
    }
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
internal fun PhoneTransferScreen(back: () -> Unit) {
    Scaffold(topBar = {
        TopAppBar(title = { Text("手机换机") }, navigationIcon = {
            TextButton(onClick = back) { Text("返回") }
        })
    }) { inset ->
        Column(Modifier.fillMaxSize().padding(inset).imePadding().verticalScroll(rememberScrollState()).padding(16.dp)) {
            PersonalSettingsBackupSection()
        }
    }
}
