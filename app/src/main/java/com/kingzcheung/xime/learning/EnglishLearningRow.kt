package com.kingzcheung.xime.learning

import androidx.compose.foundation.*
import androidx.compose.foundation.layout.*
import androidx.compose.ui.platform.LocalViewConfiguration
import androidx.compose.ui.platform.ViewConfiguration
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.VolumeUp
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.luminance
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.buildAnnotatedString
import androidx.compose.ui.text.SpanStyle
import androidx.compose.ui.text.withStyle
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.unit.IntOffset
import androidx.compose.ui.unit.IntRect
import androidx.compose.ui.unit.IntSize
import androidx.compose.ui.unit.LayoutDirection
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.window.Popup
import androidx.compose.ui.window.PopupPositionProvider
import androidx.compose.ui.window.PopupProperties
import androidx.compose.ui.unit.Dp
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext

private var pronunciationTable: Map<String,List<List<String>>>? = null
private suspend fun dictionary(context: android.content.Context): Map<String,List<List<String>>> = withContext(Dispatchers.IO) {
    synchronized(Phonics) {
        pronunciationTable ?: run {
            val words = HashMap<String,MutableList<List<String>>>()
            context.assets.open("learning/cmudict.dict").bufferedReader().useLines { lines -> lines.forEach { line ->
                val pieces = line.substringBefore('#').trim().split(Regex("\\s+"))
                if (pieces.size > 1) words.getOrPut(pieces[0].substringBefore('(')) { mutableListOf() }.add(pieces.drop(1))
            } }
            words.toMap().also { pronunciationTable = it }
        }
    }
}

const val ENGLISH_LEARNING_ROW_DP = 44

/** Keyboard-owned row: double tap replaces, explicit long press replaces and requests SEND. */
@OptIn(ExperimentalFoundationApi::class)
@Composable
fun EnglishLearningRow(controller: EnglishLearningController?, pinyin: String = "", onEditPinyin: (() -> Unit)? = null, showPinyin:Boolean=false) {
    if (controller == null) return
    val result by controller.result
    var expanded by controller.phonicsExpanded
    val context = LocalContext.current
    val colors = MaterialTheme.colorScheme
    val englishScroll = rememberScrollState()
    LaunchedEffect(result.english) { englishScroll.scrollTo(0) }
    val vowelColor = if (colors.surface.luminance() < .5f) Color(0xFF80CBC4) else Color(0xFF00695C)
    val consonantColor = if (colors.surface.luminance() < .5f) Color(0xFFFFCC80) else Color(0xFF8E24AA)
    Column(Modifier.fillMaxWidth().background(colors.surface)
        .testTag("english-learning")) {
        Row(Modifier.fillMaxWidth().height(ENGLISH_LEARNING_ROW_DP.dp).padding(horizontal = 4.dp), verticalAlignment = Alignment.CenterVertically) {
            Box(Modifier.size(44.dp).combinedClickable(enabled = result.english.isNotEmpty(),
                onClickLabel = "朗读英语",
                onClick = { controller.speak() })
                .semantics { contentDescription = "朗读英语" }.testTag("learning-speaker"),
                contentAlignment = Alignment.Center) {
                Icon(Icons.Default.VolumeUp, null, tint = if (result.english.isNotEmpty()) colors.onSurface else colors.onSurfaceVariant)
            }
            Column(Modifier.weight(1f).fillMaxHeight().combinedClickable(enabled = result.english.isNotEmpty(),
                onClickLabel = "双击英文替换输入框", onClick = {}, onDoubleClick = { controller.replace() },
                onLongClickLabel = "长按发送英文", onLongClick = { controller.replace(send=true) })
                .testTag("learning-english"), verticalArrangement = Arrangement.Center) {
                Text(when { result.pending -> "正在本地翻译…"; result.error.isNotEmpty() -> result.error; result.english.isEmpty() -> "输入中文，在这里学英语"; else -> result.english },
                    color = if (result.error.isNotEmpty()) colors.error else colors.onSurface, fontSize = 15.sp,
                    lineHeight = 19.sp, maxLines = 1, softWrap = false, modifier = Modifier.horizontalScroll(englishScroll))
                if (showPinyin && pinyin.isNotBlank()) Text(pinyin, fontSize = 12.sp, lineHeight = 15.sp, maxLines = 1, softWrap = false,
                    color = colors.onSurfaceVariant, modifier = Modifier.height(16.dp).fillMaxWidth().horizontalScroll(rememberScrollState())
                        .clickable(enabled = onEditPinyin != null) { onEditPinyin?.invoke() })
            }
            TextButton(enabled = result.english.isNotEmpty(), onClick = { expanded = !expanded }) { Text(if (expanded) "收起" else "拼读") }
        }
        if (expanded) {
            var entries by remember(result.english) { mutableStateOf<List<Phonics.Entry>?>(null) }
            var failed by remember(result.english) { mutableStateOf(false) }
            LaunchedEffect(result.english) {
                try { val table = dictionary(context); entries = Phonics.words(result.english).map { Phonics.entry(it,table) } }
                catch (_: Exception) { failed = true }
            }
            Column(Modifier.fillMaxWidth().height(180.dp).verticalScroll(rememberScrollState()).padding(10.dp)) {
                Text("美式词典发音 · 字母组合对齐（不是音节切分）", fontSize = 12.sp, color = colors.onSurfaceVariant)
                if (entries == null) Text(if (failed) "发音词典暂不可用" else "加载本地发音词典…")
                entries.orEmpty().forEach { entry ->
                    Column(Modifier.fillMaxWidth().clickable { controller.speak(entry.word) }.padding(vertical = 6.dp)) {
                        Text(entry.word, fontSize = 16.sp, fontWeight = FontWeight.Medium, color = colors.onSurface)
                        if (entry.units.isNotEmpty()) {
                            val text = buildAnnotatedString { entry.units.forEachIndexed { i, unit ->
                                if (i > 0) append(" · ")
                                withStyle(SpanStyle(color = when(unit.kind) {
                                    "元音组合" -> vowelColor; "辅音组合" -> consonantColor; else -> colors.onSurfaceVariant
                                }, fontWeight = FontWeight.Bold)) { append(unit.letters) }
                            } }
                            Text(text, fontSize = 21.sp)
                            Text(entry.units.joinToString("  ") { "${it.letters} /${it.sound}/（${it.kind}）" }, fontSize = 12.sp, color = colors.onSurface)
                        } else Text("暂不可靠拆分，按完整词典读音学习", fontSize = 12.sp, color = colors.onSurfaceVariant)
                        Text(if (entry.pronunciations.isEmpty()) "词典未收录，点击尝试系统离线朗读" else entry.pronunciations.joinToString(" 或 ") { "/$it/" }, fontSize = 14.sp, color = colors.onSurface)
                    }
                }
            }
        }
    }
}
