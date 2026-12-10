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
import com.kingzcheung.xime.settings.AutomaticSettingsBackup
import com.kingzcheung.xime.webdav.WebDav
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
    var undo by remember { mutableStateOf(false) }
    val automatic by AutomaticSettingsBackup.status.collectAsState()
    LaunchedEffect(Unit) { AutomaticSettingsBackup.initialize(context) }
    fun run(block:suspend ()->String) {
        busy=true; message=""
        scope.launch {
            try { message=withContext(Dispatchers.IO){block()} }
            catch(e:Exception) { if(e is kotlinx.coroutines.CancellationException)throw e; message=e.message?:"操作未完成，请重试" }
            finally { busy=false }
        }
    }
    Column(verticalArrangement=Arrangement.spacedBy(6.dp)) {
        Text("复用我的个性化设置",style=MaterialTheme.typography.titleMedium)
        Text("新手机连接同一账号和文件夹后，选择要采用的习惯；恢复前会保留本机设置。",style=MaterialTheme.typography.bodySmall)
        Row(Modifier.fillMaxWidth(), verticalAlignment = androidx.compose.ui.Alignment.CenterVertically) {
            Column(Modifier.weight(1f)) {
                Text("自动备份个性化设置")
                Text("修改后自动保存布局、主题和偏好，每台手机保留最新一份；其他手机不会自动恢复。",style=MaterialTheme.typography.bodySmall)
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
        Text("词库学习记录可用下方按钮手动完整备份。",style=MaterialTheme.typography.bodySmall)
        Button(enabled=!busy,onClick={run { check(WebDav.isConfigured(context)){"请先保存坚果云连接"}; "已保存并校验："+PersonalSettingsBackup.upload(context) }}){Text("备份当前个性化设置")}
        OutlinedButton(enabled=!busy,onClick={run {
            check(WebDav.isConfigured(context)){"请先保存坚果云连接"}
            val list=PersonalSettingsBackup.list(context)
            withContext(Dispatchers.Main){entries=list}
            if(list.isEmpty())"还没有个性化设置备份，请先在旧手机备份" else "请选择要复用的版本"
        }}){Text("选择云端设置恢复")}
        Text("包含键盘布局、主题、英语学习与发音设置、词库及学习记录。API Key、插件独立配置、网盘密码、模型文件和资料库附件不在此备份中。",style=MaterialTheme.typography.bodySmall)
        if(PersonalSettingsBackup.rollbackFile(context).exists()) TextButton(enabled=!busy,onClick={undo=true}){Text("恢复本机上一次恢复前的设置")}
        if(busy) Text("正在处理…",style=MaterialTheme.typography.bodySmall)
        if(message.isNotEmpty()) Text(message,style=MaterialTheme.typography.bodySmall)
    }
    entries?.let { list -> AlertDialog(onDismissRequest={entries=null},title={Text("选择个性化设置")},text={Column(Modifier.heightIn(max=360.dp).verticalScroll(rememberScrollState())) {
        if(list.isEmpty())Text("暂无备份")
        list.forEachIndexed { i,e -> TextButton(onClick={entries=null;selected=e}) { Column {
            Text((if(i==0)"最新 · " else "")+PersonalSettingsBackup.displayName(e.name))
            if(e.modifiedAt>0)Text(SimpleDateFormat("yyyy-MM-dd HH:mm").format(Date(e.modifiedAt)),style=MaterialTheme.typography.bodySmall)
        } } }
    }},confirmButton={TextButton(onClick={entries=null}){Text("取消")}}) }
    selected?.let { entry -> AlertDialog(onDismissRequest={selected=null},title={Text("采用这份设置？")},text={Text("${entry.name}\n\n将恢复键盘习惯，手动完整备份还包含词库学习记录。本机现有设置会先保留一份，连接账号和资料库不变。模型需在新手机单独下载。")},confirmButton={TextButton(onClick={selected=null;run {
        val bytes=WebDavBackup.download(context,entry.name)
        PersonalSettingsBackup.restore(context,bytes)
        "已恢复，重新打开键盘即可使用"
    }}){Text("采用这份设置")}},dismissButton={TextButton(onClick={selected=null}){Text("取消")}}) }
    if(undo) AlertDialog(onDismissRequest={undo=false},title={Text("恢复本机旧设置？")},text={Text("使用上一次恢复云端设置前保留的本机设置。")},confirmButton={TextButton(onClick={undo=false;run {
        PersonalSettingsBackup.restore(context,PersonalSettingsBackup.rollbackFile(context).readBytes())
        "已恢复本机旧设置"
    }}){Text("恢复")}},dismissButton={TextButton(onClick={undo=false}){Text("取消")}})
}
