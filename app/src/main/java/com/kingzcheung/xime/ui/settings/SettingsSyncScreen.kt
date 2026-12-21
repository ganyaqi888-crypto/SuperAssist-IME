package com.kingzcheung.xime.ui.settings

import android.content.pm.PackageManager
import com.kingzcheung.xime.platform.AndroidPlatform
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.Sync
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.unit.dp
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.compose.LocalLifecycleOwner
import androidx.lifecycle.repeatOnLifecycle
import com.kingzcheung.xime.settings.SettingsSync
import com.kingzcheung.xime.settings.SettingsSync.Role
import com.kingzcheung.xime.settings.SharedSettings
import com.kingzcheung.xime.ui.i18n.Text
import kotlinx.coroutines.delay
import org.json.JSONObject

@Composable
internal fun SettingsSyncObserver() {
    val app = LocalContext.current.applicationContext
    val lifecycle = LocalLifecycleOwner.current.lifecycle
    LaunchedEffect(lifecycle) {
        lifecycle.repeatOnLifecycle(Lifecycle.State.RESUMED) {
            while (true) {
                SettingsSync.poll(app)
                delay(25000)
            }
        }
    }
}

@Composable
internal fun SyncEntry(open: () -> Unit) {
    val state by SettingsSync.state.collectAsState()
    val count = state.reviews.size
    IconButton(onClick = open) {
        BadgedBox(badge = { if (count > 0) Badge(containerColor = Color(0xFFDE2424)) {
            Text(count.toString(),color = Color.White)
        } }) {
            Icon(Icons.Default.Sync, contentDescription = if (count > 0) "设置同步，待审核 " + count else "设置同步")
        }
    }
}

private fun reviewLine(path: String, previous: String?, next: String): String {
    val key = path.substringAfter('/')
    if (path == SharedSettings.CONNECTION) return "AI 接口、密钥与模型名（整组替换，内容隐藏）"
    if (path == SharedSettings.MODELS) return "已安装模型清单"
    if (path.startsWith("ai/")) return "AI 助手 · " + when (key) {
        "systemPrompt" -> "系统提示词"
        "skills_v1" -> "自定义技能"
        else -> "参数"
    }
    if (path.startsWith("file/")) return "布局或方案文件"
    val title = when (key) {
        "sound_enabled" -> "按键音"
        "sound_volume" -> "按键音量"
        "paired_symbols" -> "成对符号"
        "stt_auto_punctuation" -> "语音自动标点"
        "digit_smart_punctuation" -> "数字智能标点"
        "swipe_up_hints_enabled" -> "上滑提示"
        "swipe_down_hints_enabled" -> "下滑提示"
        "dark_mode" -> "深色模式"
        "smart_prediction_enabled" -> "智能预测"
        else -> if (key.matches(Regex("[a-zA-Z0-9_]{1,64}"))) key else "个性化设置"
    }
    fun display(value: String?): String {
        if (value.isNullOrEmpty()) return "默认"
        val item = JSONObject(value)
        return when (item.optString("t")) {
            "b" -> if (item.getBoolean("v")) "开启" else "关闭"
            "i", "l", "f" -> item.get("v").toString()
            else -> "已设置"
        }
    }
    return title + "  ·  " + display(previous) + " → " + display(next)
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
internal fun SettingsSyncScreen(back: () -> Unit, transfer: () -> Unit) {
    val c = LocalContext.current
    val state by SettingsSync.state.collectAsState()
    var choose by remember { mutableStateOf<Role?>(null) }
    var decision by remember { mutableStateOf<Pair<SettingsSync.Review,Boolean>?>(null) }
    var reset by remember { mutableStateOf(false) }
    var permitted by remember { mutableStateOf(c.checkSelfPermission("android.permission.POST_NOTIFICATIONS") == PackageManager.PERMISSION_GRANTED) }
    val ask = rememberLauncherForActivityResult(ActivityResultContracts.RequestPermission()) { permitted = it }
    Scaffold(topBar = { TopAppBar(title = { Text("设置同步") },navigationIcon = {
        TextButton(onClick = back) { Text("返回") }
    },actions = {
        if (state.busy) CircularProgressIndicator(Modifier.padding(end=16.dp).size(20.dp),strokeWidth=2.dp)
        else if (state.role != Role.OFF) TextButton(onClick = { SettingsSync.poll(c) }) { Text("立即同步") }
    }) }) { inset ->
        Column(Modifier.fillMaxSize().padding(inset).verticalScroll(rememberScrollState()).padding(16.dp),
            verticalArrangement = Arrangement.spacedBy(12.dp)) {
            Text(when(state.role) {
                Role.OFF -> "独立使用"
                Role.HOST -> "本机是主机"
                Role.FOLLOW -> "跟随主机 · " + state.host
                Role.OFFER -> "只提议，不接收"
            },style = MaterialTheme.typography.titleLarge)
            if (state.message.isNotBlank()) Text(state.message)
            if (state.last > 0) Text("第 " + state.version + " 版  ·  最近同步 " +
                java.text.SimpleDateFormat("MM-dd HH:mm:ss",java.util.Locale.ROOT).format(java.util.Date(state.last)),
                style=MaterialTheme.typography.bodySmall)
            if (state.role == Role.HOST) {
                Text("待审核 · " + state.reviews.size,style=MaterialTheme.typography.titleMedium)
                for (review in state.reviews) Card(Modifier.fillMaxWidth()) {
                    Column(Modifier.padding(16.dp),verticalArrangement=Arrangement.spacedBy(8.dp)) {
                        Text(review.name + " · " + review.request.changes.size + " 项",style=MaterialTheme.typography.titleMedium)
                        if (review.newer) Text("主机已有新版本，请核对本次变更。其他设置不会被覆盖。")
                        for ((k,v) in review.request.changes) Text(reviewLine(k,review.previous[k],v))
                        Row {
                            Button(enabled = !state.busy,onClick = { decision = review to true }) { Text("采纳") }
                            TextButton(enabled = !state.busy,onClick = { decision = review to false }) { Text("不采纳") }
                        }
                    }
                }
                if (AndroidPlatform.postNotifications && !permitted) OutlinedButton(onClick = {
                    ask.launch("android.permission.POST_NOTIFICATIONS")
                }) { Text("开启系统通知") }
                Text("有新提议时，设置首页的同步图标会显示红点。系统通知和桌面角标取决于手机权限与桌面设置。")
            }
            if (state.pending > 0) Text("等待主机审核 " + state.pending + " 项，暂时保留本机修改")
            if (state.kept > 0) {
                Text("有 " + state.kept + " 项仅保留在本机")
                if (state.role == Role.FOLLOW) TextButton(enabled=!state.busy,onClick={reset=true}) { Text("这些项目重新跟随主机") }
            }
            Text("设备角色",style=MaterialTheme.typography.titleMedium)
            fun label(role: Role) = when (role) {
                Role.HOST -> "设为主机"
                Role.FOLLOW -> "跟随主机设置"
                Role.OFFER -> "只提议，不接收"
                Role.OFF -> if (state.role == Role.HOST) "释放主机" else "独立使用，停止同步"
            }
            for (mode in Role.entries) {
                if (mode == state.role || (mode == Role.HOST && state.role != Role.OFF) ||
                    (state.role == Role.HOST && mode != Role.OFF)) continue
                OutlinedButton(enabled = !state.busy, onClick={choose=mode},modifier=Modifier.fillMaxWidth()) { Text(label(mode)) }
            }
            Text("主机改动自动发布。成员的修改只作为提议，主机确认后才分发。未采纳的改动留在成员本机。只提议模式不应用主机改动。")
            Text("仅供自己的可信设备。加密同步键盘、语音、布局、模型清单和 AI 配置（含接口、密钥及提示词）。主题、背景图和外观习惯各设备独立。隐私模式、个人学习库、剪贴板和账号权限留在本机。后台同步可能因省电策略延迟。",style=MaterialTheme.typography.bodySmall)
            Text("给别人使用时，保持独立模式，使用对方自己的网盘，勿分享换机码。", style=MaterialTheme.typography.bodySmall)
            TextButton(onClick=transfer) { Text("换机与加密备份") }
            choose?.let { role ->
                AlertDialog(onDismissRequest={choose=null},title={Text(label(role))},text={Text(when (role) {
                    Role.HOST -> "将本机设置加密发布到当前网盘。已跟随的可信设备会采用主机设置。"
                    Role.FOLLOW -> "接收主机的设置和 AI 连接配置。仍在审核中的修改和本机保留项会受到保护。"
                    Role.OFFER -> "保留本机设置。今后本机修改会加密提交给主机审核，不自动采用主机设置。"
                    Role.OFF -> "保留现有设置，不再同步。已发出的提议可能仍在主机上。"
                })},confirmButton={TextButton(onClick={choose=null;SettingsSync.select(c,role)}) {Text("确认")}},
                    dismissButton={TextButton(onClick={choose=null}) {Text("取消")}})
            }
        }
    }
    decision?.let { (review,yes) ->
        AlertDialog(onDismissRequest={decision=null},title={Text(if (yes) "采纳并发布？" else "不采纳这次提议？")},
            text={Text(if (yes) "采用 " + review.name + " 的本次修改，其他跟随设备将同步。" else "主机不变，成员保留自己的选择。")},
            confirmButton={TextButton(onClick={decision=null;SettingsSync.decide(c,review,yes)}) {Text(if (yes) "确认采纳" else "确认不采纳")}},
            dismissButton={TextButton(onClick={decision=null}) {Text("取消")}})
    }
    if (reset) AlertDialog(onDismissRequest={reset=false},title={Text("恢复跟随？")},text={Text("仅清除本机保留项。待审核提议不会被覆盖。")},
        confirmButton={TextButton(onClick={reset=false;SettingsSync.select(c,Role.FOLLOW,true)}) {Text("确认跟随")}},
        dismissButton={TextButton(onClick={reset=false}) {Text("取消")}})
}
