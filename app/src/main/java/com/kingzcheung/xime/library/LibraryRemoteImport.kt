package com.kingzcheung.xime.library
import java.io.File
import org.json.JSONObject

/** Private bounded staging, committed only after all parent relationships have been scanned. */
internal class LibraryRemoteImport(private val root:File) {
    private var bytes=0L
    private val entries=linkedMapOf<String,Pair<LibraryHistorical,Boolean>>()
    init {root.mkdirs();root.listFiles().orEmpty().filter{it.name.endsWith(".tmp")&&LibraryRecord.uuid.matches(it.name.removeSuffix(".tmp"))}.forEach{it.delete()};bytes=root.listFiles().orEmpty().filter{it.extension=="json"}.sumOf{it.length()};check(bytes<=2L*1024*1024*1024){"恢复暂存容量已满，正式资料未修改"}}
    private fun path(revision:String):File {require(LibraryRecord.uuid.matches(revision));return File(root,"$revision.json")}
    fun cached(revision:String):LibraryRecord? {val f=path(revision);if(!f.exists())return null;require(f.length()<=256*1024){"恢复暂存记录过大"};return LibraryRecord.parse(JSONObject(f.readText())).also{check(it.revision==revision)}}
    fun add(r:LibraryRecord) {
        com.kingzcheung.xime.cloud.SyncCancellation.check();r.validate();val f=path(r.revision)
        if(!f.exists()){val data=r.json().toString().toByteArray(Charsets.UTF_8);check(bytes+data.size<=2L*1024*1024*1024&&root.usableSpace>=data.size+128L*1024*1024){"恢复暂存空间不足，正式资料未修改"}
            val temp=File(root,"${r.revision}.tmp");try{temp.writeBytes(data);check(temp.renameTo(f));bytes+=data.size}finally{temp.delete()}}
        entries[r.revision]=LibraryHistorical.from(r) to r.deleted
    }
    data class Resolved(val heads:List<LibraryRecord>,val historical:Map<String,LibraryHistorical>)
    fun resolve(existing:Map<String,LibraryHistorical>,compact:Boolean):Resolved {
        val graph=existing.toMutableMap();entries.forEach{(key,value)->graph[key]=value.first}
        val hidden=graph.values.flatMap{h->h.parents.filter{graph[it]?.id==h.id}}.toSet()
        val heads=mutableListOf<LibraryRecord>();val historical=linkedMapOf<String,LibraryHistorical>();var size=0L
        for((revision,entry) in entries){com.kingzcheung.xime.cloud.SyncCancellation.check();if(compact&&(entry.second||revision in hidden))historical[revision]=entry.first
            else {val r=cached(revision)?:error("恢复暂存缺失");size+=r.json().toString().toByteArray(Charsets.UTF_8).size;check(size<=24L*1024*1024){"有效资料正文超过本机容量，已保留恢复暂存"};heads+=r}}
        return Resolved(heads,historical)
    }
    fun clear(){root.listFiles().orEmpty().filter{it.extension=="json"&&LibraryRecord.uuid.matches(it.nameWithoutExtension)}.forEach{it.delete()}}
}
