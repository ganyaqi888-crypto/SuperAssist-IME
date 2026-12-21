package com.kingzcheung.xime.library
import org.json.JSONArray
import org.json.JSONObject
import java.security.MessageDigest

internal data class LibraryHistorical(val id:String,val parents:List<String>,val digest:String) {
    fun json()=JSONObject().put("id",id).put("parents",JSONArray(parents)).put("digest",digest)
    companion object {
        fun digest(r:LibraryRecord)=MessageDigest.getInstance("SHA-256").digest(r.json().toString().toByteArray(Charsets.UTF_8)).joinToString(""){"%02x".format(it)}
        fun from(r:LibraryRecord)=LibraryHistorical(r.id,r.parents,digest(r))
        fun parse(j:JSONObject):LibraryHistorical {val p=j.getJSONArray("parents");return LibraryHistorical(j.getString("id"),(0 until p.length()).map{p.getString(it)},j.getString("digest")).also{require(LibraryRecord.uuid.matches(it.id)&&it.parents.size<=64&&it.parents.all(LibraryRecord.uuid::matches)&&LibraryRecord.sha.matches(it.digest))}}
        fun hidden(records:Collection<LibraryRecord>,history:Map<String,LibraryHistorical>):Set<String> {
            val ids=history.mapValues{it.value.id}.toMutableMap();records.forEach{ids[it.revision]=it.id}
            return (records.map{it.id to it.parents}+history.values.map{it.id to it.parents}).flatMap{(id,parents)->parents.filter{ids[it]==id}}.toSet()
        }
        fun compact(records:MutableMap<String,LibraryRecord>,history:MutableMap<String,LibraryHistorical>,uploaded:MutableSet<String>) {
            val hidden=hidden(records.values,history)
            records.values.filter{it.revision in uploaded&&(it.deleted||it.revision in hidden)}.toList().forEach{r->history[r.revision]=from(r);records.remove(r.revision);uploaded.remove(r.revision)}
        }
    }
}
