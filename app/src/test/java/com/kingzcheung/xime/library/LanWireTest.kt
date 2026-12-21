package com.kingzcheung.xime.library
import org.junit.Assert.*
import org.junit.Test
import java.io.*
class LanWireTest {
 @Test fun crossImplementationFixture(){val hex="000102030405060708090a0b0b43983bac8bb67eff2ee7abd7800019f6a4e2f2bfb2c5881207f3255bfdaafe400841";val frame=hex.chunked(2).map{it.toInt(16).toByte()}.toByteArray();assertEquals("LAN interop fixture",LanWire(ByteArray(32){it.toByte()}).open(frame).toString(Charsets.UTF_8))}
 @Test fun roundTripAndUniqueNonce(){val w=LanWire(ByteArray(32){it.toByte()});val a=w.seal("sample".toByteArray());val b=w.seal("sample".toByteArray());assertFalse(a.contentEquals(b));assertEquals("sample",w.open(a).toString(Charsets.UTF_8))}
 @Test fun alteredCiphertextRejected(){val w=LanWire(ByteArray(32));val a=w.seal(ByteArray(100));a[a.lastIndex]=(a.last().toInt() xor 1).toByte();try{w.open(a);fail("tampering accepted")}catch(_:javax.crypto.AEADBadTagException){}}
 @Test fun wrongPairingKeyRejected(){val a=LanWire(ByteArray(32)).seal(ByteArray(100));try{LanWire(ByteArray(32){1}).open(a);fail("foreign device accepted")}catch(_:javax.crypto.AEADBadTagException){}}
 @Test fun boundedFrameRejectsAllocationAttack(){val bytes=ByteArrayOutputStream();DataOutputStream(bytes).writeInt(Int.MAX_VALUE);try{LanWire(ByteArray(32)).read(DataInputStream(ByteArrayInputStream(bytes.toByteArray())));fail("oversized frame accepted")}catch(_:IllegalArgumentException){}}
 @Test fun networkByteOrderRoundTrip(){val bytes=ByteArrayOutputStream();val w=LanWire(ByteArray(32));w.write(DataOutputStream(bytes),"hello".toByteArray());assertEquals("hello",w.read(DataInputStream(ByteArrayInputStream(bytes.toByteArray()))).toString(Charsets.UTF_8))}
}
