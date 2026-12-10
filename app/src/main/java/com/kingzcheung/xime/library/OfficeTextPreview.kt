package com.kingzcheung.xime.library

import java.io.File
import java.util.zip.ZipFile

/** Bounded content-only preview. Never executes macros, scripts, links or embedded objects. */
object OfficeTextPreview {
    private const val MAX_XML=8*1024*1024
    private const val MAX_TEXT=100000
    private fun elements(tag:String)=Regex("<(?:[A-Za-z0-9_]+:)?$tag(?:\\s[^>]*)?>(.*?)</(?:[A-Za-z0-9_]+:)?$tag>",setOf(RegexOption.DOT_MATCHES_ALL))
    private fun decode(s:String)=s.replace("&lt;","<").replace("&gt;",">").replace("&quot;","\"").replace("&apos;","'").replace("&amp;","&")
    private fun text(s:String)=elements("t").findAll(s).joinToString(""){decode(it.groupValues[1])}
    fun read(file:File,extension:String):String {
        var consumed=0
        ZipFile(file).use { zip ->
            fun xml(name:String):String {
                val e=zip.getEntry(name)?:return ""
                require(e.size<=MAX_XML) {"文档内容过大，无法内置预览"}
                val bytes=zip.getInputStream(e).use{it.readNBytes(MAX_XML-consumed+1)}
                consumed+=bytes.size;require(consumed<=MAX_XML){"文档内容过大，无法内置预览"}
                return bytes.toString(Charsets.UTF_8).also{require(!it.contains("<!DOCTYPE",true)){"不支持包含文档类型声明的文件"}}
            }
            val out=StringBuilder()
            fun append(s:String) {if(out.length<MAX_TEXT) out.append(s.take(MAX_TEXT-out.length)).append('\n')}
            when(extension.lowercase()) {
                "docx" -> elements("p").findAll(xml("word/document.xml")).take(10000).forEach{append(text(it.value))}
                "pptx" -> zip.entries().asSequence().map{it.name}.filter{it.matches(Regex("ppt/slides/slide[0-9]+\\.xml"))}.sortedBy{it.substringAfter("slide", "").filter(Char::isDigit).toIntOrNull()?:0}.take(200).forEachIndexed{i,name->
                    append("— 第 ${i+1} 页 —");elements("p").findAll(xml(name)).take(2000).forEach{append(text(it.value))}
                }
                "xlsx" -> {
                    val strings=elements("si").findAll(xml("xl/sharedStrings.xml")).take(20000).map{text(it.value)}.toList()
                    zip.entries().asSequence().map{it.name}.filter{it.matches(Regex("xl/worksheets/sheet[0-9]+\\.xml"))}.sorted().take(100).forEachIndexed{i,name->
                        append("— 工作表 ${i+1} —")
                        elements("row").findAll(xml(name)).take(2000).forEach { row ->
                            append(elements("c").findAll(row.value).take(100).joinToString("  |  ") { cell ->
                                val value=elements("v").find(cell.value)?.groupValues?.get(1).orEmpty()
                                when {Regex("\\bt=[\"']s[\"']").containsMatchIn(cell.value.substringBefore('>')) -> strings.getOrNull(value.toIntOrNull()?:-1).orEmpty()
                                    "inlineStr" in cell.value.substringBefore('>') -> text(cell.value)
                                    else -> decode(value)}
                            })
                        }
                    }
                }
                else -> error("不支持此文档格式")
            }
            return out.toString().ifBlank{"未找到可预览文字（可能仅包含图片或加密内容）"} + if(out.length>=MAX_TEXT) "\n……内容较长，仅预览前 100000 字符" else ""
        }
    }
}
