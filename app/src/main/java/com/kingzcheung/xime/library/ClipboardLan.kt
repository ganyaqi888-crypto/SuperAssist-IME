package com.kingzcheung.xime.library

import android.content.Context
import com.kingzcheung.xime.cloud.BaiduAccount
import com.kingzcheung.xime.settings.IncognitoState
import com.kingzcheung.xime.settings.SettingsPreferences
import kotlinx.coroutines.*
import org.json.JSONObject
import org.json.JSONArray
import java.io.*
import java.net.*
import java.security.MessageDigest
import java.util.Base64
import java.util.UUID
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.Semaphore

/** Only the temporary archive participates; trusted installation provisions a device-specific pair file. */
internal object ClipboardLan {
 private const val PORT=38471
 private const val MAX_ATTACHMENT=LanChunks.LIMIT
 private val scope=CoroutineScope(SupervisorJob()+Dispatchers.IO)
 private var started=false
 private var appContext:Context?=null
 private fun wifi()=appContext?.getSystemService(android.net.ConnectivityManager::class.java)?.let{m->m.allNetworks.firstOrNull{m.getNetworkCapabilities(it)?.hasTransport(android.net.NetworkCapabilities.TRANSPORT_WIFI)==true}}
 private var config:JSONObject?=null
 private var wire:LanWire?=null
 private data class Peer(val address:InetAddress,val port:Int,val seen:Long,val stream:Int)
 private val failedUntil=ConcurrentHashMap<String,Long>()
 private val peers=ConcurrentHashMap<String,Peer>()
 private val acknowledged=ConcurrentHashMap<String,MutableSet<String>>()
 private val receiving=Semaphore(4)
 @Volatile private var bypassCloud=false
 private fun allowed(s:LibraryStore):Boolean = s.clipboard && ClipboardTransferPolicy.allowed(s.prefs.getBoolean("sync",false),SettingsPreferences.isIncognito(s.context)||IncognitoState.active,IncognitoState.passwordField,IncognitoState.clipboardSearch) &&
  com.kingzcheung.xime.cloud.CloudSelection.selected(s.context)==com.kingzcheung.xime.cloud.CloudProvider.BAIDU &&
  config?.optString("account")==BaiduAccount.identityCheck(s.context)
 @Synchronized fun start(s:LibraryStore){
  if(!s.clipboard||started)return
  started=true;appContext=s.context.applicationContext
  scope.launch {
   while(config==null){
    try{
     val target=File(s.context.noBackupFilesDir,"lan-pair.json")
     val staged=File(s.context.getExternalFilesDir(null),"lan-pair.json")
     if(!target.exists()&&staged.exists()){
      require(staged.length() in 1..8192);val candidate=JSONObject(staged.readText());validate(candidate,s.context)
      val atomic=android.util.AtomicFile(target);val out=atomic.startWrite()
      try{out.write(candidate.toString().toByteArray());atomic.finishWrite(out)}catch(e:Exception){atomic.failWrite(out);throw e}
      staged.delete()
     }
     if(target.exists()){val candidate=JSONObject(target.readText());validate(candidate,s.context);wire=LanWire(Base64.getDecoder().decode(candidate.getString("key")));config=candidate}
    }catch(_:Exception){s.status.value="局域网配对不可用，继续使用网盘"}
    if(config==null)delay(2000)
   }
   serve(s)
  }
 }
 private fun validate(c:JSONObject,context:Context){
  require(c.getInt("v")==1&&LibraryRecord.uuid.matches(c.getString("device")))
  require(c.getString("account")==BaiduAccount.identityCheck(context))
  require(Base64.getDecoder().decode(c.getString("key")).size==32)
  require(c.getLong("since")>0&&c.getJSONArray("peers").length() in 1..8)
  for(i in 0 until c.getJSONArray("peers").length())require(LibraryRecord.uuid.matches(c.getJSONArray("peers").getString(i)))
 }
 private fun receipt(s:LibraryStore,direction:String,r:LibraryRecord){LanTiming.record(s.context,"lan_"+direction,r.hash);try{File(s.context.getExternalFilesDir(null),"lan-$direction-receipt.json").writeText(JSONObject().put("channel","lan").put("time",System.currentTimeMillis()).put("hash",r.hash).put("revision",r.revision).toString())}catch(_:Exception){}}
 private fun members()=(0 until config!!.getJSONArray("peers").length()).map{config!!.getJSONArray("peers").getString(it)}
 private fun self()=config!!.getString("device")
 private fun privateAddress(a:InetAddress)=a is Inet4Address && a.isSiteLocalAddress && !a.isLoopbackAddress
 private fun packet(j:JSONObject)=wire!!.seal(j.toString().toByteArray())
 private fun decode(b:ByteArray)=JSONObject(wire!!.open(b).toString(Charsets.UTF_8))
 private suspend fun serve(s:LibraryStore){
  while(currentCoroutineContext().isActive){
   try{
    val localNetwork=wifi()
    ServerSocket(0,8).use{server->
     server.soTimeout=1000
     DatagramSocket(null).use{udp->
      udp.reuseAddress=true;udp.broadcast=true;udp.bind(InetSocketAddress(PORT));udp.soTimeout=1000
      localNetwork?.bindSocket(udp)
      coroutineScope{
       val listener=launch{while(isActive){try{val socket=server.accept();if(privateAddress(socket.inetAddress)&&receiving.tryAcquire())launch{try{receive(s,socket)}catch(_:Exception){}finally{socket.close();receiving.release()}}else socket.close()}catch(_:SocketTimeoutException){}}}
       val discovery=launch{while(isActive){try{val p=DatagramPacket(ByteArray(2048),2048);udp.receive(p);if(!allowed(s)||!privateAddress(p.address))continue;val j=decode(p.data.copyOf(p.length));val id=j.getString("from");if(id in members()&&j.getString("op")=="hello"&&kotlin.math.abs(System.currentTimeMillis()-j.getLong("time"))<120000){val port=j.getInt("port");if(port in 1024..65535)peers[id]=Peer(p.address,port,System.currentTimeMillis(),j.optInt("stream",1))}}catch(_:Exception){}}}
       val workers=members().flatMap { id -> listOf(false,true).map { bulk -> launch {
        val wake=kotlinx.coroutines.channels.Channel<Unit>(kotlinx.coroutines.channels.Channel.CONFLATED)
        val changes=launch { s.heads.collect { wake.trySend(Unit) } }
        try { while(isActive) {
         if(allowed(s)) { val peer=peers[id]
          if(peer!=null&&System.currentTimeMillis()-peer.seen<6000) {
           val ack=acknowledged.getOrPut(id){ConcurrentHashMap.newKeySet()}
           try {
            for(r in s.all().filter{it.time>=config!!.getLong("since")&&it.id !in s.expiredIds()&&(it.bytes>2*1024*1024)==bulk}.sortedByDescending{it.time}) {
             if(r.revision in ack||r.bytes>MAX_ATTACHMENT||(r.hash.isNotEmpty()&&s.file(r)==null))continue
             push(peer,id,s,r);ack.add(r.revision);receipt(s,"sent",r);s.status.value="局域网直传已送达"
            }
            if(!bulk){val expired=JSONArray(s.expiredIds().sorted());val marker="expired-"+MessageDigest.getInstance("SHA-256").digest(expired.toString().toByteArray()).joinToString(""){"%02x".format(it)}
             if(marker !in ack){exchange(peer,id,JSONObject().put("op","expire").put("expired",expired).put("marker",marker),marker);ack.add(marker)}}
           }catch(_:Exception){failedUntil[id]=System.currentTimeMillis()+3000;bypassCloud=false}
          }
         }
         withTimeoutOrNull(1000){wake.receive()}
        }}finally{changes.cancel();wake.close()}
       } } }
       try{while(isActive){
        if(wifi()!=localNetwork)break
        bypassCloud=false
        if(allowed(s)){
         val bytes=packet(JSONObject().put("op","hello").put("stream",2).put("from",self()).put("port",server.localPort).put("time",System.currentTimeMillis()))
         NetworkInterface.getNetworkInterfaces().toList().filter{it.isUp&&!it.isLoopback}.flatMap{it.interfaceAddresses}.filter{it.broadcast!=null&&privateAddress(it.address)}.forEach{try{udp.send(DatagramPacket(bytes,bytes.size,it.broadcast,PORT))}catch(_:Exception){}}
         bypassCloud=members().all{id->val p=peers[id];p!=null&&System.currentTimeMillis()-p.seen<6000&&failedUntil.getOrDefault(id,0L)<System.currentTimeMillis()} && s.all().filter{it.id !in s.expiredIds()}.all{it.bytes<=MAX_ATTACHMENT&&(it.hash.isEmpty()||s.file(it)!=null)}
        }
        delay(1000)
       }}finally{workers.forEach{it.cancel()};listener.cancel();discovery.cancel();server.close();udp.close()}
      }
     }
    }
   }catch(_:Exception){bypassCloud=false;delay(2000)}
  }
 }
 fun preferLocal(s:LibraryStore):Boolean=allowed(s)&&bypassCloud&&!ClipboardTransferPolicy.cloudMaintenance(s.all(),s.prefs.getInt("retention_days",0),s.offlineHashes(),System.currentTimeMillis())
 private fun push(peer:Peer,id:String,s:LibraryStore,r:LibraryRecord){
  LanTiming.record(s.context,"send_start",r.hash)
  if(peer.stream<2){require(r.bytes<=8L*1024*1024);val j=JSONObject().put("op","push").put("record",r.json());if(r.hash.isNotEmpty())j.put("data",Base64.getEncoder().encodeToString(s.file(r)!!.readBytes()));exchange(peer,id,j,r.revision);return}
  val ticket=UUID.randomUUID().toString();val deadline=System.currentTimeMillis()+180000
  val check={require(allowed(s)&&System.currentTimeMillis()<deadline)}
  (wifi()?.socketFactory?.createSocket()?:Socket()).use{socket->socket.connect(InetSocketAddress(peer.address,peer.port),1500);socket.soTimeout=10000;socket.tcpNoDelay=true
   val input=DataInputStream(socket.getInputStream());val output=DataOutputStream(socket.getOutputStream())
   wire!!.write(output,JSONObject().put("op","stream").put("from",self()).put("to",id).put("ticket",ticket).put("record",r.json()).toString().toByteArray())
   val ready=JSONObject(wire!!.read(input,8192).toString(Charsets.UTF_8));require(ready.getString("from")==id&&ready.getString("ticket")==ticket)
   if(ready.getBoolean("need")){s.file(r)!!.inputStream().use{LanChunks.send(wire!!,output,it,r.bytes,ticket,check)}}
   val ack=JSONObject(wire!!.read(input,8192).toString(Charsets.UTF_8));require(ack.getString("from")==id&&ack.getString("ticket")==ticket&&ack.getString("ok")==r.revision)
  }
 }

 private fun exchange(peer:Peer,id:String,j:JSONObject,expected:String){
  val ticket=UUID.randomUUID().toString();j.put("from",self()).put("to",id).put("ticket",ticket)
  (wifi()?.socketFactory?.createSocket()?:Socket()).use{socket->socket.connect(InetSocketAddress(peer.address,peer.port),1500);socket.soTimeout=5000
   wire!!.write(DataOutputStream(socket.getOutputStream()),j.toString().toByteArray())
   val ack=JSONObject(wire!!.read(DataInputStream(socket.getInputStream())).toString(Charsets.UTF_8))
   require(ack.getString("from")==id&&ack.getString("ticket")==ticket&&ack.getString("ok")==expected)
  }
 }
 private fun receive(s:LibraryStore,socket:Socket){
  socket.soTimeout=10000;socket.tcpNoDelay=true;if(!allowed(s))return
  val j=JSONObject(wire!!.read(DataInputStream(socket.getInputStream())).toString(Charsets.UTF_8))
  val from=j.getString("from");require(from in members()&&j.getString("to")==self())
  if(j.getString("op")=="expire"){
   val entries=j.getJSONArray("expired");require(entries.length()<=100000)
   val ids=(0 until entries.length()).map{entries.getString(it)}.toSet();require(allowed(s));s.expire(ids)
   val marker=j.getString("marker");require(marker.matches(Regex("expired-[a-f0-9]{64}")))
   wire!!.write(DataOutputStream(socket.getOutputStream()),JSONObject().put("from",self()).put("ticket",j.getString("ticket")).put("ok",marker).toString().toByteArray());return
  }
  val streaming=j.getString("op")=="stream";require(streaming||j.getString("op")=="push")
  val r=LibraryRecord.parse(j.getJSONObject("record"));require(r.kind!="category"&&r.bytes<=MAX_ATTACHMENT&&r.id !in s.expiredIds())
  val need=r.hash.isNotEmpty()&&s.file(r)==null
  if(streaming)wire!!.write(DataOutputStream(socket.getOutputStream()),JSONObject().put("from",self()).put("ticket",j.getString("ticket")).put("need",need).toString().toByteArray())
  if(need){
   val tmp=File(s.attachmentDir,".lan-${UUID.randomUUID()}");val deadline=System.currentTimeMillis()+180000
   try{if(streaming){tmp.outputStream().use{LanChunks.receive(wire!!,DataInputStream(socket.getInputStream()),it,r.bytes,r.hash,j.getString("ticket")){require(allowed(s)&&System.currentTimeMillis()<deadline)}}}
    else{require(r.bytes<=8L*1024*1024);val bytes=Base64.getDecoder().decode(j.getString("data"));require(bytes.size.toLong()==r.bytes);LibraryStore.copyChecked(bytes.inputStream(),tmp,r.hash,r.bytes)}
    require(allowed(s));val target=File(s.attachmentDir,r.hash);if(!target.exists())check(tmp.renameTo(target)||s.file(r)!=null)
   }finally{tmp.delete()}
  }
  require(allowed(s));s.merge(listOf(r));acknowledged.getOrPut(from){ConcurrentHashMap.newKeySet()}.add(r.revision)
  receipt(s,"received",r);s.status.value="已通过局域网收到剪贴板"
  wire!!.write(DataOutputStream(socket.getOutputStream()),JSONObject().put("from",self()).put("ticket",j.getString("ticket")).put("ok",r.revision).toString().toByteArray())
 }
}
