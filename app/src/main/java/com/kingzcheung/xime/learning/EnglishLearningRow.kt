package com.kingzcheung.xime.learning

import androidx.compose.foundation.*
import androidx.compose.foundation.layout.*
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.VolumeUp
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.Path
import androidx.compose.ui.graphics.StrokeCap
import androidx.compose.ui.graphics.StrokeJoin
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.graphics.luminance
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.selected
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.buildAnnotatedString
import androidx.compose.ui.text.SpanStyle
import androidx.compose.ui.text.PlatformTextStyle
import androidx.compose.ui.text.withStyle
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.platform.LocalDensity
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withContext
import kotlin.math.ceil

@Volatile private var pronunciationTable: Map<String,List<List<String>>>? = null
private val pronunciationMutex = Mutex()
private suspend fun dictionary(context: android.content.Context): Map<String,List<List<String>>> = withContext(Dispatchers.IO) {
    pronunciationMutex.withLock {
        pronunciationTable ?: run {
            val loadingContext = currentCoroutineContext()
            val words = HashMap<String,MutableList<List<String>>>()
            val whitespace = Regex("\\s+")
            context.assets.open("learning/cmudict.dict").bufferedReader().useLines { lines -> lines.forEachIndexed { index, line ->
                if (index % 256 == 0) loadingContext.ensureActive()
                val pieces = line.substringBefore('#').trim().split(whitespace)
                if (pieces.size > 1) words.getOrPut(pieces[0].substringBefore('(')) { mutableListOf() }.add(pieces.drop(1))
            } }
            loadingContext.ensureActive()
            words.toMap().also { pronunciationTable = it }
        }
    }
}

const val ENGLISH_LEARNING_ROW_DP = 44
private const val EXAMPLE_ENGLISH = InlinePronunciation.IDLE_EXAMPLE

// The row is deliberately single-line: show the complete text even when a literal tail has line breaks.
// This is presentation-only; controller.replace() keeps the original translation untouched.
private fun inlineEnglishDisplay(text: String): String =
    text.replace('\r', ' ').replace('\n', ' ').replace('\t', ' ')

/** The service uses this same allocation; a third pinyin line must not overflow the IME. */
fun englishLearningRowHeightDp(showPinyin: Boolean, fontScale: Float = 1f): Int {
    val scale = fontScale.takeIf { it.isFinite() && it > 0f }?.coerceAtLeast(1f) ?: 1f
    return ceil((ENGLISH_LEARNING_ROW_DP + if (showPinyin) 14 else 0) * scale).toInt()
}

/** Keyboard-owned row: double tap replaces, explicit long press replaces and requests SEND. */
@OptIn(ExperimentalFoundationApi::class)
@Composable
fun EnglishLearningRow(controller: EnglishLearningController?, pinyin: String = "", onEditPinyin: (() -> Unit)? = null, showPinyin:Boolean=false) {
    if (controller == null) return
    val result by controller.result
    var expanded by controller.phonicsExpanded
    val context = LocalContext.current.applicationContext
    val colors = MaterialTheme.colorScheme
    val englishScroll = rememberScrollState()
    var speedMenu by remember { mutableStateOf(false) }
    val hasTranslation = result.ready
    var wantChinese by remember(result.source) { mutableStateOf(false) }
    val checkChinese = wantChinese
    val chineseScroll = rememberScrollState()
    // Keep the idle strip quiet; learning content comes only from actual input.
    val showingExample = false
    val displayEnglish = if (showingExample) EXAMPLE_ENGLISH else result.english.takeIf { hasTranslation }.orEmpty()
    val preview = remember(displayEnglish) { if (displayEnglish.length > 1800) displayEnglish.take(1800).dropLastWhile { it.isHighSurrogate() } + "…（仅预览，双击填入全文）" else displayEnglish }
    var table by remember { mutableStateOf(pronunciationTable) }
    var dictionaryFailed by remember { mutableStateOf(false) }
    LaunchedEffect(context) {
        try { table = dictionary(context); dictionaryFailed = false }
        catch (cancelled: CancellationException) { throw cancelled }
        catch (_: Exception) { dictionaryFailed = true }
    }
    var inlineWords by remember(displayEnglish) { mutableStateOf<List<InlinePronunciation.Word>?>(
        if (showingExample) InlinePronunciation.sentence(EXAMPLE_ENGLISH, emptyMap()) else null) }
    LaunchedEffect(displayEnglish, table) {
        if (displayEnglish.isEmpty()) return@LaunchedEffect
        try {
            inlineWords = withContext(Dispatchers.Default) { InlinePronunciation.sentence(preview, table.orEmpty()) }
        } catch (cancelled: CancellationException) { throw cancelled }
        catch (_: Exception) { inlineWords = null }
    }
    LaunchedEffect(displayEnglish) { englishScroll.scrollTo(0) }
    val compactTextStyle = LocalTextStyle.current.copy(platformStyle = PlatformTextStyle(includeFontPadding = false))
    val rowHeight = englishLearningRowHeightDp(showPinyin, LocalDensity.current.fontScale)
    val chunkColors = if (colors.surface.luminance() < .5f)
        listOf(Color(0xFFFF8A80), Color(0xFF82B1FF), Color(0xFFFFD180))
    else listOf(Color(0xFFB3261E), Color(0xFF174EA6), Color(0xFF765800))
    val vowelColor = if (colors.surface.luminance() < .5f) Color(0xFF80CBC4) else Color(0xFF00695C)
    val consonantColor = if (colors.surface.luminance() < .5f) Color(0xFFFFCC80) else Color(0xFF8E24AA)
    Column(Modifier.fillMaxWidth().background(colors.surface)
        .testTag("english-learning")) {
        Row(Modifier.fillMaxWidth().height(rowHeight.dp).padding(horizontal = 4.dp), verticalAlignment = Alignment.CenterVertically) {
            Box(Modifier.size(44.dp).combinedClickable(
                onClickLabel = "朗读英语", onLongClickLabel = "选择朗读速度",
                onLongClick = { speedMenu = true },
                onClick = { if (showingExample) controller.speakExample() else controller.speak() })
                .semantics { contentDescription = "朗读英语" }.testTag("learning-speaker"),
                contentAlignment = Alignment.Center) {
                Icon(Icons.Default.VolumeUp, null, tint = if (hasTranslation || showingExample) colors.onSurface else colors.onSurfaceVariant)
                // IME menus must not take focus away from the editor: a focusable
                // popup triggers an input-view restart and dismisses itself immediately.
                DropdownMenu(expanded = speedMenu, onDismissRequest = { speedMenu = false },
                    properties = androidx.compose.ui.window.PopupProperties(focusable = false)) {
                    EnglishSpeechSpeed.entries.forEach { speed ->
                        val selectedSpeed = controller.speechSpeed() == speed
                        DropdownMenuItem(
                            text = { Text(speed.label) },
                            leadingIcon = { RadioButton(selected = selectedSpeed, onClick = null) },
                            modifier = Modifier.semantics { selected = selectedSpeed },
                            onClick = { controller.setSpeechSpeed(speed); speedMenu = false })
                    }
                }
            }
            if (checkChinese || result.corrected.isNotEmpty()) {
                Text(if (checkChinese) "看英文" else if (result.reviewed) "中文校对" else "本地校对", color = colors.primary,
                    fontSize = 13.sp, maxLines = 1, modifier = Modifier.clickable {
                        wantChinese = !checkChinese
                    }.padding(horizontal = 5.dp, vertical = 9.dp))
            }
            Column(Modifier.weight(1f).fillMaxHeight().combinedClickable(enabled = checkChinese || hasTranslation || result.error.isNotEmpty(),
                onClickLabel = "双击译文替换输入框", onClick = { if (!checkChinese && result.error.isNotEmpty()) controller.refresh(force = true) }, onDoubleClick = { controller.replace(chinese = checkChinese, displayed = result) },
                onLongClickLabel = if (checkChinese) "采用校对后的中文" else if (result.manual || result.translation.length > 2048) "长按填入全文" else "长按发送译文", onLongClick = { controller.replace(send=!result.manual && result.translation.length <= 2048, chinese = checkChinese, displayed = result) })
                .testTag("learning-english"), verticalArrangement = Arrangement.Center) {
                if (checkChinese && result.corrected.isEmpty()) {
                    Text("复核后无需修改中文", color = colors.onSurfaceVariant, fontSize = 14.sp)
                } else if (checkChinese) {
                    val changes = remember(result.corrected) {
                        val start = result.source.commonPrefixWith(result.corrected).length
                        val end = (result.corrected.length - result.source.commonSuffixWith(result.corrected).length).coerceAtLeast(start)
                        val from = (start - 14).coerceAtLeast(0)
                        val until = (from + 1800).coerceAtMost(result.corrected.length)
                        buildAnnotatedString {
                            if (from > 0) append("…")
                            append(inlineEnglishDisplay(result.corrected.substring(from, start)))
                            withStyle(SpanStyle(color = colors.primary, fontWeight = FontWeight.Bold)) {
                                append(inlineEnglishDisplay(result.corrected.substring(start, minOf(end, until))))
                            }
                            if (end < until) append(inlineEnglishDisplay(result.corrected.substring(end, until)))
                            if (until < result.corrected.length) append("…")
                        }
                    }
                    Text(changes, color = colors.onSurface, fontSize = 15.sp, lineHeight = 19.sp, maxLines = 1,
                        softWrap = false, style = compactTextStyle, modifier = Modifier.horizontalScroll(chineseScroll))
                    Text("双击采用中文全文，不发送", color = colors.primary, fontSize = 11.sp,
                        lineHeight = 14.sp, maxLines = 1, style = compactTextStyle)
                } else if (result.referenceOnly || (result.ready && result.reverse)) {
                    Text(result.translation.take(1800).replace('\n', ' '), color = if (result.referenceOnly) colors.onSurfaceVariant else colors.onSurface,
                        fontSize = 15.sp, lineHeight = 19.sp, maxLines = 1, softWrap = false, style = compactTextStyle,
                        modifier = Modifier.horizontalScroll(englishScroll))
                    val label = when {
                        result.error.isNotBlank() -> "仅预译 · " + result.error
                        result.reviewing -> "预译 · AI 校译中"
                        result.pending -> "本地预译 · 等待定稿"
                        result.manual -> "核对后手动发送"
                        result.reviewed -> "AI 英译中 · 双击替换"
                        else -> "离线英译中 · 双击替换"
                    }
                    Text(label, color = if (result.error.isBlank()) colors.primary else colors.error,
                        modifier = Modifier.horizontalScroll(rememberScrollState()),
                        fontSize = 11.sp, lineHeight = 14.sp, maxLines = 1, style = compactTextStyle)
                } else if (displayEnglish.isNotEmpty()) {
                    Row(Modifier.horizontalScroll(englishScroll), verticalAlignment = Alignment.Top) {
                        Text(if (result.manual && result.ready) (if (result.reviewed) "AI · 手动发送  " else "离线 · 手动发送  ") else if (result.reviewed) "AI  " else "离线  ", color = colors.primary, fontSize = 12.sp, style = compactTextStyle)
                        val words = inlineWords
                        if (words == null) {
                            Column {
                                Text(inlineEnglishDisplay(preview), color = colors.onSurface, fontSize = 15.sp, lineHeight = 19.sp,
                                    maxLines = 1, softWrap = false, style = compactTextStyle)
                                // Reserve the hint line while background pronunciation alignment is pending.
                                Text("", fontSize = 11.sp, lineHeight = 14.sp, maxLines = 1, style = compactTextStyle)
                            }
                        } else words.forEach { word ->
                            Column(horizontalAlignment = Alignment.CenterHorizontally) {
                                val text = buildAnnotatedString {
                                    if (word.chunks.size <= 1) append(inlineEnglishDisplay(word.text))
                                    else word.chunks.forEachIndexed { index, chunk ->
                                        withStyle(SpanStyle(color = chunkColors[index % chunkColors.size])) { append(inlineEnglishDisplay(chunk)) }
                                    }
                                }
                                Text(text, color = colors.onSurface, fontSize = 15.sp, lineHeight = 19.sp,
                                    maxLines = 1, softWrap = false, style = compactTextStyle)
                                // Keep every hint under its word; the entire pair scrolls as one unit.
                                Text(word.chineseHint.orEmpty(), color = colors.onSurfaceVariant, fontSize = 11.sp,
                                    lineHeight = 14.sp, maxLines = 1, softWrap = false, style = compactTextStyle)
                            }
                        }
                    }
                } else {
                    Text(when {
                        result.reviewing -> "AI 正在校译全文" + if (result.progress > 0) " " + result.progress + "%" else ""
                        result.error.isNotEmpty() -> result.error
                        result.pending -> "本地预译中"
                        else -> result.error
                    },
                        color = if (result.error.isNotEmpty()) colors.error else colors.onSurface, fontSize = 15.sp,
                        lineHeight = 19.sp, maxLines = 1, softWrap = false, style = compactTextStyle,
                        modifier = Modifier.horizontalScroll(englishScroll))
                }
                if (showPinyin && pinyin.isNotBlank()) Text(pinyin, fontSize = 12.sp, lineHeight = 15.sp, maxLines = 1, softWrap = false,
                    color = colors.onSurfaceVariant, style = compactTextStyle,
                    modifier = Modifier.fillMaxWidth().horizontalScroll(rememberScrollState())
                        .clickable(enabled = onEditPinyin != null) { onEditPinyin?.invoke() })
            }
            val learningAvailable = expanded || hasTranslation || showingExample
            Box(Modifier.size(44.dp).clickable(enabled = learningAvailable,
                onClickLabel = if (expanded) "收起学习" else "学习英语",
                onClick = {
                    if (expanded) controller.cancelLesson()
                    expanded = !expanded
                }).semantics { contentDescription = if (expanded) "收起学习" else "学习英语" }
                .testTag("learning-toggle"), contentAlignment = Alignment.Center) {
                val ringColor = if (expanded) colors.primary else colors.onSurface.copy(alpha = if (learningAvailable) .65f else .3f)
                val bookColor = if (learningAvailable) colors.onSurface else colors.onSurfaceVariant.copy(alpha = .5f)
                Canvas(Modifier.size(32.dp)) {
                    val unit = size.minDimension / 32f
                    drawCircle(ringColor, radius = 15f * unit, style = Stroke(1.2f * unit))
                    val pages = Path().apply {
                        moveTo(16f * unit, 12f * unit)
                        cubicTo(13f * unit, 10f * unit, 10f * unit, 9.5f * unit, 8f * unit, 10.5f * unit)
                        lineTo(8f * unit, 21f * unit)
                        cubicTo(10f * unit, 20f * unit, 13f * unit, 21f * unit, 16f * unit, 23f * unit)
                        cubicTo(19f * unit, 21f * unit, 22f * unit, 20f * unit, 24f * unit, 21f * unit)
                        lineTo(24f * unit, 10.5f * unit)
                        cubicTo(22f * unit, 9.5f * unit, 19f * unit, 10f * unit, 16f * unit, 12f * unit)
                        close()
                    }
                    drawPath(pages, bookColor, style = Stroke(1.25f * unit, cap = StrokeCap.Round, join = StrokeJoin.Round))
                    drawLine(bookColor, Offset(16f * unit, 12f * unit), Offset(16f * unit, 23f * unit),
                        strokeWidth = 1.25f * unit, cap = StrokeCap.Round)
                    val dot = Offset(26f * unit, 5f * unit)
                    drawCircle(colors.surface, radius = 3f * unit, center = dot)
                    drawCircle(if (learningAvailable) colors.primary else ringColor, radius = 1.6f * unit, center = dot)
                }
            }
        }
        if (expanded) {
            var showWordDetails by remember(displayEnglish) { mutableStateOf(false) }
            val sentenceScroll = rememberScrollState()
            val wordScroll = rememberScrollState()
            val lesson by controller.lesson
            val lessonEnglish by controller.lessonEnglish
            val lessonLoading by controller.lessonLoading
            val localLesson = remember(displayEnglish) { LearningLesson.localLesson(preview) }
            val currentLesson = lesson.takeIf { lessonEnglish == displayEnglish } ?: localLesson
            val currentLessonLoading = lessonLoading && lessonEnglish == displayEnglish
            var entries by remember(displayEnglish) { mutableStateOf<List<Phonics.Entry>?>(null) }
            var failed by remember(displayEnglish) { mutableStateOf(false) }
            LaunchedEffect(displayEnglish) { sentenceScroll.scrollTo(0); wordScroll.scrollTo(0) }
            LaunchedEffect(displayEnglish, table, showWordDetails) {
                if (!showWordDetails || entries != null) return@LaunchedEffect
                val loaded = table ?: return@LaunchedEffect
                try {
                    entries = withContext(Dispatchers.Default) {
                        Phonics.words(preview).map { Phonics.entry(it, loaded) }
                    }
                    failed = false
                } catch (cancelled: CancellationException) { throw cancelled }
                catch (_: Exception) { failed = true }
            }
            Column(Modifier.fillMaxWidth().height(180.dp).testTag("learning-panel")) {
                Row(Modifier.fillMaxWidth()) {
                    TextButton(onClick = { showWordDetails = false },
                        modifier = Modifier.weight(1f).semantics { selected = !showWordDetails },
                        colors = ButtonDefaults.textButtonColors(contentColor = if (!showWordDetails) colors.primary else colors.onSurfaceVariant)) {
                        Text("句子讲解", fontWeight = if (!showWordDetails) FontWeight.Bold else FontWeight.Normal)
                    }
                    TextButton(onClick = { showWordDetails = true },
                        modifier = Modifier.weight(1f).semantics { selected = showWordDetails },
                        colors = ButtonDefaults.textButtonColors(contentColor = if (showWordDetails) colors.primary else colors.onSurfaceVariant)) {
                        Text("单词拼读", fontWeight = if (showWordDetails) FontWeight.Bold else FontWeight.Normal)
                    }
                }
                HorizontalDivider(color = colors.outlineVariant)
                Column(Modifier.weight(1f).fillMaxWidth()
                    .verticalScroll(if (showWordDetails) wordScroll else sentenceScroll)
                    .padding(horizontal = 10.dp, vertical = 6.dp)) {
                    if (!showWordDetails) {
                        Text(preview, fontSize = 16.sp, lineHeight = 22.sp,
                            fontWeight = FontWeight.Medium, color = colors.onSurface)
                        Spacer(Modifier.height(6.dp))
                        TextButton(enabled = (hasTranslation || showingExample) && displayEnglish.length <= LearningLesson.MAX_INPUT_CHARACTERS && !currentLessonLoading,
                            onClick = { controller.requestLesson(displayEnglish) },
                            modifier = Modifier.testTag("learning-ai-lesson")) { Text("AI 讲解") }
                        Text(if (displayEnglish.length > LearningLesson.MAX_INPUT_CHARACTERS) "长文仅预览，AI 讲解限 2048 字" else "使用 AI 全能助手的接口，仅发送当前英文", fontSize = 12.sp,
                            lineHeight = 17.sp, color = colors.onSurfaceVariant)
                        if (currentLessonLoading) {
                            Row(Modifier.padding(top = 8.dp), verticalAlignment = Alignment.CenterVertically) {
                                CircularProgressIndicator(Modifier.size(18.dp), strokeWidth = 2.dp)
                                Spacer(Modifier.width(8.dp))
                                Text("正在生成讲解…", fontSize = 13.sp, color = colors.onSurfaceVariant)
                            }
                        }
                        Spacer(Modifier.height(8.dp))
                        if (currentLesson != null) {
                            if (currentLesson.text.isNotBlank()) Text(currentLesson.text,
                                fontSize = 14.sp, lineHeight = 21.sp, color = colors.onSurface)
                            if (currentLesson.notice.isNotBlank()) Text(currentLesson.notice,
                                fontSize = 12.sp, lineHeight = 18.sp,
                                color = if (currentLesson.status == LearningLesson.Status.ERROR) colors.error else colors.onSurfaceVariant)
                        } else Text("查看中文含义、句子结构和表达用法。", fontSize = 13.sp, color = colors.onSurfaceVariant)
                    } else {
                        Text("美式词典发音 · 中文为近似拟音；≈ 表示词典有多种读法，请结合听音。颜色仅用于可对齐的发音组合。", fontSize = 12.sp, color = colors.onSurfaceVariant)
                        if (entries == null) Text(if (failed || dictionaryFailed) "发音词典暂不可用" else "加载本地发音词典…")
                        entries.orEmpty().forEach { entry ->
                            Column(Modifier.fillMaxWidth().clickable(enabled = hasTranslation || showingExample) {
                                if (showingExample) controller.speakExample(entry.word) else controller.speak(entry.word)
                            }.padding(vertical = 6.dp)) {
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
    }
}
