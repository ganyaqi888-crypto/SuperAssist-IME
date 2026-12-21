package com.kingzcheung.xime.ui.settings

import androidx.compose.foundation.layout.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.filled.ArrowBack
import androidx.compose.material.icons.filled.AutoAwesome
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.unit.dp
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.compose.LifecycleEventEffect
import com.kingzcheung.xime.plugin.ExtensionManager
import com.kingzcheung.xime.plugin.core.config.IPluginConfigurable
import com.kingzcheung.xime.plugin.core.runtime.PluginManager
import com.kingzcheung.xime.settings.BuiltinAiAssistant
import com.kingzcheung.xime.settings.SettingsPreferences
import com.kingzcheung.xime.ui.i18n.Text
import kotlinx.coroutines.launch

/** Shared schema and encrypted store with the keyboard and English lessons. */
@Composable
internal fun AssistantSettingsTab(onInstalled: () -> Unit) {
    val context = LocalContext.current
    val id = BuiltinAiAssistant.ID
    val scope = rememberCoroutineScope()
    var revision by remember { mutableIntStateOf(0) }
    LifecycleEventEffect(Lifecycle.Event.ON_RESUME) { revision++ }
    val active = remember(revision) { runCatching { ExtensionManager.getPluginById(id) }.getOrNull() }
    val detached = remember(active, revision) { if (active == null) runCatching { PluginManager.openForSettings(id) }.getOrNull() else null }
    DisposableEffect(detached) { onDispose { runCatching { detached?.onUnload() } } }
    val plugin = (active ?: detached) as? IPluginConfigurable
    var enabled by remember(revision) { mutableStateOf(SettingsPreferences.isPluginEnabled(context, id)) }
    var toggling by remember { mutableStateOf(false) }
    Column(Modifier.fillMaxSize().imePadding().verticalScroll(rememberScrollState()).padding(16.dp),
        verticalArrangement = Arrangement.spacedBy(12.dp)) {
        if (plugin != null) {
            SettingsToggleItem(
                icon = Icons.Default.AutoAwesome, title = "AI 全能助手",
                subtitle = "在键盘里问答、回复、改写和翻译。英语学习也使用这里的模型配置。",
                checked = enabled,
                onCheckedChange = { on ->
                    if (!toggling) {
                        toggling = true
                        scope.launch {
                            try { setToolPluginEnabled(context, id, on) }
                            finally { toggling = false; revision++ }
                        }
                    }
                },
            )
            Text("在线请求会发送到你配置的服务。开启加密换机后，接口地址、API Key 和模型名称可一起恢复。",
                style = MaterialTheme.typography.bodySmall)
            PluginConfigFormScreen(pluginId = id, plugin = plugin, pluginName = "AI 全能助手",
                onBack = {}, embedded = true)
        } else {
            Text("AI 助手尚未就绪。可稍后重试，或在已安装的插件中检查状态。")
            OutlinedButton(onClick = { revision++ }) { Text("重新检查") }
        }
        TextButton(onClick = onInstalled) { Text("管理已安装的插件") }
    }
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
internal fun MorePluginsScreen(onBack: () -> Unit, onInstalled: () -> Unit, onDetail: (String) -> Unit) {
    Scaffold(topBar = {
        TopAppBar(title = { Text("更多插件") },
            navigationIcon = { IconButton(onClick = onBack) {
                Icon(Icons.AutoMirrored.Filled.ArrowBack, contentDescription = "返回")
            } },
            actions = { TextButton(modifier = Modifier.testTag("market-installed"), onClick = onInstalled) { Text("已安装") } })
    }) { inset -> Box(Modifier.fillMaxSize().padding(inset)) { PluginsMarketTab(onDetail) } }
}
