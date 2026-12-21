package com.kingzcheung.xime.library
import org.junit.Test
import org.junit.Assert.*
import java.io.*
import java.security.MessageDigest
class LanChunksTest {
 private val wire=LanWire(ByteArray(32){it.toByte()})
 private val ticket="00000000-0000-0000-0000-000000000001"
 private val data=ByteArray(600123){(it*31).toByte()}
 private fun hash(b:ByteArray)=MessageDigest.getInstance("SHA-256").digest(b).joinToString(""){"%02x".format(it)}
 private fun encoded():ByteArray=ByteArrayOutputStream().also{LanChunks.send(wire,DataOutputStream(it),data.inputStream(),data.size.toLong(),ticket)}.toByteArray()
 private fun receive(b:ByteArray,h:String=hash(data),id:String=ticket):ByteArray=ByteArrayOutputStream().also{LanChunks.receive(wire,DataInputStream(b.inputStream()),it,data.size.toLong(),h,id)}.toByteArray()
 private fun rejected(block:()->Unit){try{block();fail("must reject")}catch(e:Exception){}}
 @Test fun multipleChunks(){assertArrayEquals(data,receive(encoded()))}
 @Test fun corruptCiphertext(){val b=encoded();b[50]=(b[50].toInt() xor 1).toByte();rejected{receive(b)}}
 @Test fun truncated(){rejected{receive(encoded().dropLast(2).toByteArray())}}
 @Test fun differentTicket(){rejected{receive(encoded(),id="00000000-0000-0000-0000-000000000002")}}
 @Test fun wrongHash(){rejected{receive(encoded(),h="0".repeat(64))}}
 @Test fun sizeLimit(){rejected{LanChunks.send(wire,DataOutputStream(ByteArrayOutputStream()),data.inputStream(),LanChunks.LIMIT+1,ticket)}}
 @Test fun reordered(){val input=DataInputStream(encoded().inputStream());val a=wire.read(input);val b=wire.read(input);val out=ByteArrayOutputStream();wire.write(DataOutputStream(out),b);wire.write(DataOutputStream(out),a);rejected{receive(out.toByteArray())}}
 @Test fun oversizedFrameBeforeAllocation(){val out=ByteArrayOutputStream();DataOutputStream(out).writeInt(LanWire.MAX_FRAME);rejected{wire.read(DataInputStream(out.toByteArray().inputStream()),LanChunks.CHUNK+40)}}
}
