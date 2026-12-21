package com.kingzcheung.xime.service

// 只在本地中文定稿时补明显的句界。不要给单独的人名、型号、网址或短搜索词统一加句号。
private val timeCommand = Regex(
    """^((?:(?:今天|明天|后天|今晚|周[一二三四五六日天])\s*)?(?:(?:早上|上午|中午|下午|晚上|凌晨)\s*)?(?:[零一二两三四五六七八九十\d]{1,3}点(?:半|[零一二三四五六七八九十\d]{1,3}分)?|\d{1,2}[:：]\d{2}))\s*(?=(?:请|记得|麻烦|帮我|把|我们|我会|你去|安排|通知|提醒))""")
private val timeOnly = Regex("""(?:今天|明天|后天|今晚)?(?:早上|上午|中午|下午|晚上|凌晨)?(?:[零一二两三四五六七八九十\d]{1,3}点(?:半|[零一二三四五六七八九十\d]{1,3}分)?|\d{1,2}[:：]\d{2})""")
private val questionEnd = Regex("""(?:吗|呢|么|好不好|行不行|对不对|可不可以|是不是|多少钱|几点钟|怎么办)$""")
private val sentenceCue = Regex("""^(?:我[们想要会在已明今]|你[们要记看帮]|请|麻烦|帮我|记得|把|今天|明天|后天|刚才|现在|已经|如果|这个|这批|大家)|(?:了|吧|好的|谢谢|收到)$""")
private val literalMark = Regex("""(?:逗号|句号|问号|叹号)$""")
private val protectedText = Regex("""(?:[@/\\]|www\.|[a-zA-Z0-9]\.[a-zA-Z]|\d{7,}|[\r\n])""")

internal fun completeChineseSentence(text: String): String {
    val raw = text.trim()
    if (raw.isEmpty() || timeOnly.matches(raw) || protectedText.containsMatchIn(raw) || raw.count { it in '一'..'鿿' } < 2) return text
    val result = timeCommand.replaceFirst(raw, "$1，")
    val clause = result.substringAfterLast('。').substringAfterLast('？').substringAfterLast('！').trim()
    if (clause.isEmpty() || !clause.last().isLetterOrDigit() || literalMark.containsMatchIn(clause)) return result
    if (questionEnd.containsMatchIn(clause) && !clause.endsWith("什么") && !clause.endsWith("这么") &&
        !clause.endsWith("那么")) return "$result？"
    if (clause.count { it in '一'..'鿿' } >= 5 &&
        (result != raw || sentenceCue.containsMatchIn(clause) || '，' in clause)) return "$result。"
    return result
}
