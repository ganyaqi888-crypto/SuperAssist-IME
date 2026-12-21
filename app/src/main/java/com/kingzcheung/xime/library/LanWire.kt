package com.kingzcheung.xime.library

import java.security.SecureRandom
import javax.crypto.Cipher
import javax.crypto.spec.GCMParameterSpec
import javax.crypto.spec.SecretKeySpec
import java.io.DataInputStream
import java.io.DataOutputStream

/** Authenticated wire format shared with Windows. No account tokens or clipboard data in discovery. */
internal class LanWire(key: ByteArray) {
    private val key = SecretKeySpec(key.copyOf().also { require(it.size == 32) }, "AES")
    private val random = SecureRandom()
    fun seal(bytes: ByteArray): ByteArray {
        require(bytes.size <= MAX_FRAME - 28)
        val nonce=ByteArray(12).also(random::nextBytes)
        val cipher=Cipher.getInstance("AES/GCM/NoPadding")
        cipher.init(Cipher.ENCRYPT_MODE,key,GCMParameterSpec(128,nonce))
        cipher.updateAAD(AAD)
        return nonce + cipher.doFinal(bytes)
    }
    fun open(bytes: ByteArray): ByteArray {
        require(bytes.size in 28..MAX_FRAME)
        val cipher=Cipher.getInstance("AES/GCM/NoPadding")
        cipher.init(Cipher.DECRYPT_MODE,key,GCMParameterSpec(128,bytes.copyOfRange(0,12)))
        cipher.updateAAD(AAD)
        return cipher.doFinal(bytes,12,bytes.size-12)
    }
    fun write(out:DataOutputStream,bytes:ByteArray){val frame=seal(bytes);out.writeInt(frame.size);out.write(frame);out.flush()}
    fun read(input:DataInputStream,maxPlain:Int=MAX_FRAME-28):ByteArray{require(maxPlain in 0..MAX_FRAME-28);val size=input.readInt();require(size in 28..maxPlain+28);return open(ByteArray(size).also(input::readFully))}
    companion object {
        const val MAX_FRAME=16*1024*1024
        val AAD="SuperAssist.LAN.1".toByteArray(Charsets.US_ASCII)
    }
}
