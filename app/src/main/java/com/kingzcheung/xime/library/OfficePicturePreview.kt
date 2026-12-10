package com.kingzcheung.xime.library

import android.util.Base64
import org.json.JSONArray
import org.json.JSONObject
import org.w3c.dom.Element
import java.io.File
import java.util.zip.ZipFile
import javax.xml.parsers.DocumentBuilderFactory

/** Standard slide pictures omitted by the pinned renderer; does not execute embedded objects. */
internal object OfficePicturePreview {
    fun pptx(file:File):String=ZipFile(file).use { zip->
        val factory=DocumentBuilderFactory.newInstance().apply {
            isNamespaceAware=true
            isExpandEntityReferences=false
            // Android's XML parser does not implement every Xerces feature.
            runCatching{setFeature("http://apache.org/xml/features/disallow-doctype-decl",true)}
            runCatching{setFeature("http://xml.org/sax/features/external-general-entities",false)}
            runCatching{setFeature("http://xml.org/sax/features/external-parameter-entities",false)}
        }
        fun xml(path:String)=zip.getEntry(path)?.let {e->
            require(e.size in 0..(4L*1024*1024))
            val bytes=zip.getInputStream(e).use{it.readBytes()}
            val text=bytes.decodeToString(throwOnInvalidSequence=true)
            require('\u0000' !in text && !Regex("<!\\s*(DOCTYPE|ENTITY)",RegexOption.IGNORE_CASE).containsMatchIn(text))
            factory.newDocumentBuilder().apply {
                setEntityResolver { _,_->org.xml.sax.InputSource(java.io.StringReader("")) }
            }.parse(bytes.inputStream())
        }
        fun relationships(path:String):Map<String,String> {
            val result=mutableMapOf<String,String>();val nodes=xml(path)?.getElementsByTagNameNS("*","Relationship")?:return result
            for(i in 0 until nodes.length){val e=nodes.item(i) as Element;if(e.getAttribute("TargetMode")!="External")result[e.getAttribute("Id")]=e.getAttribute("Target")}
            return result
        }
        fun resolve(base:String,target:String):String? {
            val p=java.nio.file.Paths.get(base).resolve(target).normalize().toString().replace('\\','/')
            return p.takeIf{it.startsWith("ppt/")&&!it.contains("../")}
        }
        val order=xml("ppt/presentation.xml")?.getElementsByTagNameNS("*","sldId")?:return "[]"
        val rels=relationships("ppt/_rels/presentation.xml.rels")
        val result=JSONArray();var total=0L
        for(i in 0 until minOf(order.length,200)) {
            val id=(order.item(i) as Element).getAttributeNS("http://schemas.openxmlformats.org/officeDocument/2006/relationships","id")
            val slide=rels[id]?.let{resolve("ppt",it)}?:continue
            val dir=slide.substringBeforeLast('/');val filename=slide.substringAfterLast('/')
            val images=relationships("$dir/_rels/$filename.rels")
            val pics=xml(slide)?.getElementsByTagNameNS("*","pic")?:continue
            for(n in 0 until pics.length) {
                if(result.length()>=300)return result.toString()
                val pic=pics.item(n) as Element
                fun child(name:String)=(pic.getElementsByTagNameNS("*",name).item(0) as? Element)
                val imageId=child("blip")?.getAttributeNS("http://schemas.openxmlformats.org/officeDocument/2006/relationships","embed")?:continue
                val path=images[imageId]?.let{resolve(dir,it)}?:continue
                val mime=when(path.substringAfterLast('.').lowercase()){"png"->"image/png";"jpg","jpeg"->"image/jpeg";"gif"->"image/gif";"webp"->"image/webp";else->continue}
                val e=zip.getEntry(path)?:continue
                if(e.size !in 1..(8L*1024*1024)||total+e.size>32L*1024*1024)continue
                val off=child("off")?:continue;val ext=child("ext")?:continue
                fun value(e:Element,key:String)=(e.getAttribute(key).toDoubleOrNull()?:0.0)/914400.0
                val bytes=zip.getInputStream(e).use{it.readBytes()};total+=bytes.size
                result.put(JSONObject().put("slide",i).put("src","data:$mime;base64,"+Base64.encodeToString(bytes,Base64.NO_WRAP))
                    .put("x",value(off,"x")).put("y",value(off,"y")).put("w",value(ext,"cx")).put("h",value(ext,"cy"))
                    .put("rotation",(child("xfrm")?.getAttribute("rot")?.toDoubleOrNull()?:0.0)/60000.0))
            }
        }
        result.toString()
    }
}
