package com.kingzcheung.xime.library

import org.junit.Assert.*
import org.junit.Test
import java.util.zip.ZipEntry
import java.util.zip.ZipOutputStream

class OfficeTextPreviewTest {
    private fun withZip(entries:Map<String,String>,check:(java.io.File)->Unit) {
        val f=java.io.File.createTempFile("office-preview-",".zip")
        try {ZipOutputStream(f.outputStream()).use{z->entries.forEach{(name,value)->z.putNextEntry(ZipEntry(name));z.write(value.toByteArray());z.closeEntry()}};check(f)}finally{f.delete()}
    }
    @Test fun docxPreservesParagraphsAndEscapedText()=withZip(mapOf("word/document.xml" to "<w:document><w:p><w:r><w:t>您好 &amp; welcome</w:t></w:r></w:p><w:p><w:r><w:t>下一段</w:t></w:r></w:p></w:document>")) {
        assertEquals("您好 & welcome\n下一段\n",OfficeTextPreview.read(it,"docx"))
    }
    @Test fun xlsxResolvesSharedStringsAndValues()=withZip(mapOf("xl/sharedStrings.xml" to "<sst><si><t>产品</t></si></sst>","xl/worksheets/sheet1.xml" to "<sheet><row><c t=\"s\"><v>0</v></c><c><v>128</v></c><c t=\"inlineStr\"><is><t>现货</t></is></c></row></sheet>")) {
        assertTrue(OfficeTextPreview.read(it,"xlsx").contains("产品  |  128  |  现货"))
    }
    @Test fun pptxShowsSlideTextWithoutEmbeddedObjects()=withZip(mapOf("ppt/slides/slide1.xml" to "<slide><a:p><a:r><a:t>产品介绍</a:t></a:r></a:p></slide>","ppt/embeddings/object.bin" to "DO NOT SHOW")) {
        val content=OfficeTextPreview.read(it,"pptx");assertTrue(content.contains("产品介绍"));assertFalse(content.contains("DO NOT SHOW"))
    }
    @Test fun compressedOversizedXmlAndDoctypeAreRejected() {
        withZip(mapOf("word/document.xml" to "x".repeat(8*1024*1024+1))) { f->assertThrows(IllegalArgumentException::class.java){OfficeTextPreview.read(f,"docx")} }
        withZip(mapOf("word/document.xml" to "<!DOCTYPE document SYSTEM 'file:///private'><w:document/>")) {f->assertThrows(IllegalArgumentException::class.java){OfficeTextPreview.read(f,"docx")}}
    }
}
