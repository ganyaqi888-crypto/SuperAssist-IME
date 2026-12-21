package com.kingzcheung.xime.ui.settings

import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.twotone.AutoAwesome
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.filled.ArrowBack
import androidx.compose.material.icons.automirrored.twotone.Backspace
import androidx.compose.material.icons.automirrored.twotone.Undo
import androidx.compose.material.icons.filled.AutoAwesome
import androidx.compose.material.icons.filled.Build
import androidx.compose.material.icons.filled.Check
import androidx.compose.material.icons.filled.CloudDownload
import androidx.compose.material.icons.filled.Info
import androidx.compose.material.icons.filled.Settings
import androidx.compose.material.icons.twotone.Lock
import androidx.compose.material.icons.twotone.VisibilityOff
import androidx.compose.material3.Button
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.Card
import androidx.compose.material3.CardDefaults
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.RadioButton
import androidx.compose.material3.Scaffold
import androidx.compose.material3.Surface
import com.kingzcheung.xime.ui.i18n.Text
import androidx.compose.material3.TopAppBar
import androidx.compose.material3.TopAppBarDefaults
import androidx.compose.runtime.Composable
import com.kingzcheung.xime.learning.SharedHabits
import com.kingzcheung.xime.learning.PhraseSharing
import com.kingzcheung.xime.learning.HabitCloud
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import androidx.lifecycle.viewmodel.compose.viewModel
import com.kingzcheung.xime.settings.SettingsPreferences
import com.kingzcheung.xime.viewmodel.SmartPredictionSettingsViewModel

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun SmartPredictionSettingsContent(
    onBack: () -> Unit,
) {
    val context = LocalContext.current
    val viewModel: SmartPredictionSettingsViewModel = viewModel()
    val uiState by viewModel.uiState.collectAsStateWithLifecycle()

    var pendingImport by remember { mutableStateOf<android.net.Uri?>(null) }
    val exportFile = androidx.activity.compose.rememberLauncherForActivityResult(
        androidx.activity.result.contract.ActivityResultContracts.CreateDocument("application/json")
    ) { uri -> uri?.let(viewModel::exportLearningData) }
    val importFile = androidx.activity.compose.rememberLauncherForActivityResult(
        androidx.activity.result.contract.ActivityResultContracts.OpenDocument()
    ) { uri -> pendingImport = uri }
    pendingImport?.let { uri ->
        androidx.compose.material3.AlertDialog(
            onDismissRequest = { pendingImport = null },
            title = { Text("导入学习文件或文字") },
            text = { Text("新增：保留已学的，加入文件里的内容。\n替换：用文件内容替换已学的。\n也可以选普通文字文件，当作打过一遍来学。") },
            confirmButton = {
                Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    OutlinedButton(onClick = { pendingImport = null; viewModel.importLearningData(uri, merge = false) }) { Text("替换") }
                    Button(onClick = { pendingImport = null; viewModel.importLearningData(uri, merge = true) }) { Text("新增") }
                }
            },
            dismissButton = { androidx.compose.material3.TextButton(onClick = { pendingImport = null }) { Text("取消") } }
        )
    }

    LaunchedEffect(uiState.toastMessage) {
        uiState.toastMessage?.let { message ->
            viewModel.showToast(message)
            viewModel.clearToast()
        }
    }

    KeyboardSettingsScaffold("智能联想", onBack, preview = pendingImport == null,
        example = if (uiState.isEnabled) com.kingzcheung.xime.keyboard.KeyboardPanelLaunch.Example.Associations
            else com.kingzcheung.xime.keyboard.KeyboardPanelLaunch.Example.Keyboard) { modifier ->
        val listState = rememberSettingsSearchListState()
        LazyColumn(
            state = listState,
            modifier = modifier.settingsGutterScroll(listState)
                .padding(horizontal = 16.dp),
            verticalArrangement = Arrangement.spacedBy(16.dp),
            contentPadding = keyboardPreviewContentPadding(top = 8.dp, bottom = 8.dp)
        ) {
            item {
                PredictionSwitches(uiState.isEnabled, uiState.isLoading, viewModel::setEnabled)
            }

            item {
                val status by HabitCloud.status.collectAsStateWithLifecycle()
                var sharing by remember { mutableStateOf(SharedHabits.enabled(context)) }
                var phrases by remember { mutableStateOf(PhraseSharing.opted(context)) }
                SettingsSection(title = "多端学习", content = {
                    SettingsToggleItem(
                        icon = Icons.Filled.CloudDownload,
                        title = "通过百度网盘共享习惯",
                        subtitle = "同一账号共享常用单键选字，手机之间还共享重复出现的日常搭配。仅同步预设字词的编号和次数。关闭后暂停同步和使用云端偏好，保留已有数据。",
                        checked = sharing,
                        onCheckedChange = {
                            SharedHabits.toggle(context, it)
                            sharing = SharedHabits.enabled(context)
                        }
                    )
                    SettingsToggleItem(
                        icon = Icons.Filled.CloudDownload,
                        title = "额外共享常用词组",
                        subtitle = "默认关闭。各端单独开启后，同一拼法连续两次选中的预设词组会同步编号。只调整已有候选，本机优先。关闭会停止使用这些偏好，已同步的数据仍保留。",
                        checked = phrases,
                        lockMessage = if (!phrases && (!sharing || !PhraseSharing.connected(context)))
                            "请登录百度网盘并开启共享习惯" else null,
                        onCheckedChange = {
                            PhraseSharing.toggle(context,it)
                            phrases = PhraseSharing.opted(context)
                        }
                    )
                    Text(if (sharing) status else "已暂停或账号已变更", modifier = Modifier.padding(horizontal = 16.dp))
                    OutlinedButton(onClick = { HabitCloud.syncNow(context) }, enabled = sharing,
                        modifier = Modifier.padding(horizontal = 16.dp)) { Text("立即同步") }
                })
            }

            if (uiState.isEnabled) {
                item {
                    var spaceCommitEnabled by remember {
                        mutableStateOf(SettingsPreferences.isSpaceCommitAssociationEnabled(context))
                    }
                    var singleMode by remember {
                        mutableStateOf(SettingsPreferences.isSingleAssociationMode(context))
                    }
                    Column { SettingsSection(title = "联想行为", content = {
                        SettingsToggleItem(
                            icon = Icons.TwoTone.AutoAwesome,
                            title = "空格上屏联想候选",
                            subtitle = "有联想词时，按空格上屏第一个",
                            checked = spaceCommitEnabled,
                            onCheckedChange = {
                                spaceCommitEnabled = it
                                SettingsPreferences.setSpaceCommitAssociationEnabled(context, it)
                            }
                        )
                        HorizontalDivider(
                            modifier = Modifier.padding(start = 16.dp),
                            thickness = 0.5.dp,
                            color = MaterialTheme.colorScheme.outlineVariant.copy(alpha = 0.5f)
                        )
                        AssociationModeRow(
                            title = "连续联想",
                            subtitle = "选了联想词后接着出下一批，接不上时自动停",
                            isSelected = !singleMode,
                            onClick = {
                                singleMode = false
                                SettingsPreferences.setAssociationSingleMode(context, false)
                            }
                        )
                        HorizontalDivider(
                            modifier = Modifier.padding(start = 16.dp),
                            thickness = 0.5.dp,
                            color = MaterialTheme.colorScheme.outlineVariant.copy(alpha = 0.5f)
                        )
                        AssociationModeRow(
                            title = "单次联想",
                            subtitle = "选一个联想词就停，下次打字再出",
                            isSelected = singleMode,
                            onClick = {
                                singleMode = true
                                SettingsPreferences.setAssociationSingleMode(context, true)
                            }
                        )
                    })
                    // 「退格直接删字」「删字后给同音字」11-01 搬到 按键与手势 › 删除键，这里只指个路，不放第二个开关。
                    SettingsNote("退格直接删字、删字后给同音字在「按键与手势 › 删除键」。", jumps = listOf("按键与手势 › 删除键"))
                    }
                }
            }

            item {
                // 与键盘菜单「无痕」是同一个开关，两边改动立即互相反映。
                val toggles = com.kingzcheung.xime.ui.keyboard.rememberQuickToggleStates()
                SettingsSection(title = "无痕", content = {
                    SettingsToggleItem(
                        icon = Icons.TwoTone.VisibilityOff,
                        title = "无痕模式",
                        subtitle = "不学习打过的词，不记录剪贴板",
                        checked = toggles.incognito,
                        onCheckedChange = { SettingsPreferences.setIncognito(context, it) }
                    )
                    HorizontalDivider(
                        modifier = Modifier.padding(start = 16.dp),
                        thickness = 0.5.dp,
                        color = MaterialTheme.colorScheme.outlineVariant.copy(alpha = 0.5f)
                    )
                    // 删掉刚上屏的词不学习（B站反馈 10-31，默认关）；无痕开着时本来就什么都不学，置灰。
                    var unlearnRejected by remember { mutableStateOf(SettingsPreferences.isUnlearnRejectedCommit(context)) }
                    SettingsToggleItem(
                        icon = Icons.AutoMirrored.TwoTone.Backspace,
                        title = "删掉刚打的词不学习",
                        subtitle = "刚上屏就删掉的词不记进词库",
                        checked = unlearnRejected,
                        onCheckedChange = {
                            unlearnRejected = it
                            SettingsPreferences.setUnlearnRejectedCommit(context, it)
                        },
                        lockMessage = if (toggles.incognito) "无痕模式开着时不需要" else null,
                    )
                    HorizontalDivider(
                        modifier = Modifier.padding(start = 16.dp),
                        thickness = 0.5.dp,
                        color = MaterialTheme.colorScheme.outlineVariant.copy(alpha = 0.5f)
                    )
                    // 锁定词序（专业打字手，11-18，默认关）：候选顺序固定，每个位置都能盲打。
                    var lockWordOrder by remember { mutableStateOf(SettingsPreferences.isLockWordOrder(context)) }
                    SettingsToggleItem(
                        icon = Icons.TwoTone.Lock,
                        title = "锁定词序",
                        subtitle = "候选顺序固定，不随使用改变，也不记新词",
                        checked = lockWordOrder,
                        onCheckedChange = {
                            lockWordOrder = it
                            SettingsPreferences.setLockWordOrder(context, it)
                        },
                        lockMessage = if (toggles.incognito) "无痕模式开着时不需要" else null,
                    )
                    HorizontalDivider(
                        modifier = Modifier.padding(start = 16.dp),
                        thickness = 0.5.dp,
                        color = MaterialTheme.colorScheme.outlineVariant.copy(alpha = 0.5f)
                    )
                    // 学习标记（用户 11-19 要开关；11-25 小铅笔换成小圆点；11-27 他要笔／点／关自己选，默认点）：关掉只是不画，照常学习。
                    var shortCodeEnabled by remember { mutableStateOf(SettingsPreferences.shortCodeEnabled(context)) }
                    SettingsToggleItem(
                        icon = Icons.TwoTone.AutoAwesome,
                        title = "单键选字偏好",
                        subtitle = "单字母和九键单数字分别记忆。累计手选 4 次可优先显示，开启共享时综合各设备的选择。固定首位优先。",
                        checked = shortCodeEnabled,
                        onCheckedChange = {
                            shortCodeEnabled = it
                            SettingsPreferences.setShortCodeEnabled(context, it)
                        },
                        lockMessage = when {
                            toggles.incognito -> "无痕模式下暂停使用"
                            lockWordOrder -> "锁定词序时暂停使用"
                            else -> null
                        },
                    )
                    HorizontalDivider(
                        modifier = Modifier.padding(start = 16.dp),
                        thickness = 0.5.dp,
                        color = MaterialTheme.colorScheme.outlineVariant.copy(alpha = 0.5f)
                    )
                    var localPhrases by remember { mutableStateOf(SettingsPreferences.localPhraseEnabled(context)) }
                    SettingsToggleItem(
                        icon = Icons.TwoTone.AutoAwesome,
                        title = "本机常用词偏好",
                        subtitle = "未开启词组共享时，记住手选的内置常用词。九键和全键盘可互用，仅存在本机，无痕和锁定词序时暂停。",
                        checked = localPhrases,
                        onCheckedChange = {
                            localPhrases = it
                            SettingsPreferences.setLocalPhraseEnabled(context, it)
                        },
                    )
                    var learnedMarkStyle by remember { mutableStateOf(SettingsPreferences.learnedMarkStyle(context)) }
                    LearnedMarkChoice(learnedMarkStyle) {
                        learnedMarkStyle = it
                        SettingsPreferences.setLearnedMarkStyle(context, it)
                    }
                })
            }

            item {
                LearningDataControls(
                    unique = uiState.cacheSize, observations = uiState.observations,
                    profileSize = uiState.profileSize, busy = uiState.isSaving,
                    status = uiState.learningStatus,
                    onSave = viewModel::saveUserData, onRefresh = viewModel::refreshCacheSize,
                    onExport = { exportFile.launch("CyIME-personal-learning.json") },
                    // 不按类型筛：md、srt 等在很多手机上没有 text/plain 类型，选了再看内容是不是文字（用户 11-15：md 都选不了）
                    onImport = { importFile.launch(arrayOf("*/*")) }
                )
            }
        }
    }
}

@Composable
internal fun PredictionSwitches(chineseEnabled: Boolean, loading: Boolean, onChineseChange: (Boolean) -> Unit) {
    SettingsSection(title = "功能开关") {
        SettingsToggleItem(
            icon = Icons.TwoTone.AutoAwesome,
            title = "中文上屏联想",
            subtitle = "上屏后提示常接的中文词语",
            checked = chineseEnabled,
            onCheckedChange = onChineseChange,
            costItem = com.kingzcheung.xime.settings.PerformanceCosts.Item.PREDICTION,
            // 模型加载中不能再拨：加载在后台线程里取消不掉，这时关掉，加载跑完模型又装回去，开关显示关、联想实际还开着。
            enabled = !loading,
        )
        if (loading) LinearProgressIndicator(Modifier.fillMaxWidth())
        HorizontalDivider()
        EnglishSuggestionToggles()
    }
}

@Composable
private fun AssociationModeRow(
    title: String,
    subtitle: String,
    isSelected: Boolean,
    onClick: () -> Unit
) {
    Row(
        modifier = Modifier.settingsSearchAnchor(title)
            .fillMaxWidth()
            .clickable(onClick = onClick)
            .padding(16.dp),
        verticalAlignment = Alignment.CenterVertically
    ) {
        Column(modifier = Modifier.weight(1f)) {
            Text(
                text = title,
                style = MaterialTheme.typography.bodyLarge,
                fontWeight = FontWeight.Medium,
                color = if (isSelected) MaterialTheme.colorScheme.primary
                        else MaterialTheme.colorScheme.onSurface
            )
            Text(
                text = subtitle,
                style = MaterialTheme.typography.bodySmall,
                color = MaterialTheme.colorScheme.onSurfaceVariant
            )
        }
        RadioButton(selected = isSelected, onClick = onClick)
    }
}

@Composable
internal fun LearningDataControls(
    unique: Int, observations: Long, profileSize: Int, busy: Boolean, status: String,
    onSave: () -> Unit, onRefresh: () -> Unit, onExport: () -> Unit, onImport: () -> Unit,
) {
    SettingsSection(title = "用户学习数据") {
        Column(Modifier.fillMaxWidth().padding(16.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
            Text("本机学习：$unique 种组合 · 累计 $observations 次")
            Text("个人语料方案：$profileSize 条联想", color = MaterialTheme.colorScheme.onSurfaceVariant)
            Text("打字时自动学习，可导入导出。",
                style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
            // Stack actions so large fonts and narrow keyboards cannot clip labels.
            Button(onClick = onExport, enabled = !busy, modifier = Modifier.fillMaxWidth()) { Text("导出文件") }
            OutlinedButton(onClick = onImport, enabled = !busy, modifier = Modifier.fillMaxWidth()) { Text("导入学习文件") }
            if (status.isNotBlank()) Text(status, style = MaterialTheme.typography.bodySmall)
        }
    }
}
