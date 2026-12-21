package com.kingzcheung.xime.library
import android.content.Context
import java.io.File
import org.json.JSONObject
/** Opt-in diagnostic, no clipboard text or filenames, maximum 256 KB. */
internal object LanTiming {
 @Synchronized fun record(c:Context,stage:String,hash:String="") {try {
  val root=c.getExternalFilesDir(null)?:return
  if(!File(root,"lan-timing.enabled").exists())return
  val file=File(root,"lan-timing.jsonl");if(file.length()>262144)file.delete()
  file.appendText(JSONObject().put("time",System.currentTimeMillis()).put("stage",stage).put("hash",hash).toString()+"\n")
 }catch(_:Exception){}}
}
