package com.kingzcheung.xime.remote

import java.io.Closeable
import java.io.DataInputStream
import java.io.DataOutputStream
import java.io.IOException
import java.net.InetAddress
import java.net.Socket
import java.nio.ByteBuffer
import java.security.SecureRandom
import javax.crypto.Cipher
import javax.crypto.Mac
import javax.crypto.spec.GCMParameterSpec
import javax.crypto.spec.SecretKeySpec

/** A single, ephemeral session over an already configured private network. */
internal class AssistLink private constructor(
    private val socket: Socket,
    private val input: DataInputStream,
    private val output: DataOutputStream,
    private val outbound: SecretKeySpec,
    private val inbound: SecretKeySpec,
) : Closeable {
    private var sent = 0L
    private var received = 0L
    var enhanced = false
        private set
    val localHD get() = enhanced && socket.inetAddress.isSiteLocalAddress
    var streaming = false
        private set

    @Synchronized
    fun send(type: Int, data: ByteArray = byteArrayOf()) {
        require(data.size < MAX_PAYLOAD)
        val encrypted = crypt(Cipher.ENCRYPT_MODE, outbound, sent++, byteArrayOf(type.toByte()) + data)
        output.writeInt(encrypted.size)
        output.write(encrypted)
        output.flush()
    }

    fun read(): Message {
        val size = input.readInt()
        if (size !in 17..(MAX_PAYLOAD + 16)) throw IOException("Invalid frame size")
        val encrypted = ByteArray(size).also(input::readFully)
        val plain = crypt(Cipher.DECRYPT_MODE, inbound, received++, encrypted)
        return Message(plain.first().toInt() and 255, plain.copyOfRange(1, plain.size))
    }

    override fun close() = socket.close()

    fun readTimeout(milliseconds: Int) {
        socket.soTimeout = milliseconds
    }

    data class Message(val type: Int, val data: ByteArray)

    companion object {
        const val PORT = 38473
        const val WAIT = 1
        const val START = 2
        const val FRAME = 3
        const val PING = 4
        const val TOUCH = 5
        const val TEXT = 6
        const val BACK = 7
        const val STOP = 8
        const val TEXT_RESULT = 9
        const val MAX_TEXT_BYTES = 4096
        const val PAUSED = 11
        const val HOME = 12
        const val RECENTS = 13
        const val VIDEO = 14
        const val QUALITY = 15
        const val JPEG_ONLY = 16
        const val DRAG = 17
        const val ACK = 18
        const val HD_EDGE = 1600
        const val TIMEOUT_MS = 15_000
        private const val AUTH = 10
        private const val HEADER = 0x53413131
        const val MAX_PAYLOAD = 1_048_576
        private val random = SecureRandom()
        private val alphabet = "0123456789abcdef"

        fun invitation(): String = fresh(16).joinToString("") { byte ->
            val value = byte.toInt() and 255
            "${alphabet[value ushr 4]}${alphabet[value and 15]}"
        }

        fun secret(code: String): ByteArray {
            require(code.length == 32 && code.all { it in alphabet })
            return code.chunked(2).map { it.toInt(16).toByte() }.toByteArray()
        }

        // Numeric global unicast only. Invitations cannot trigger DNS or target local services.
        fun peerAddress(text: String): InetAddress {
            require(':' in text && text.length <= 39 && text.all { it == ':' || it.lowercaseChar() in alphabet })
            val address = InetAddress.getByName(text)
            require(address is java.net.Inet6Address && address.address[0].toInt() in 0x20..0x3f)
            return address
        }

        fun open(socket: Socket, secret: ByteArray, host: Boolean): AssistLink {
            socket.tcpNoDelay = true
            socket.soTimeout = 5_000
            val input = DataInputStream(socket.getInputStream().buffered())
            val output = DataOutputStream(socket.getOutputStream().buffered())
            val ownNonce = fresh(32)
            output.writeInt(HEADER)
            output.write(ownNonce)
            output.flush()
            if (input.readInt() != HEADER) throw IOException("Unsupported protocol")
            val peerNonce = ByteArray(32).also(input::readFully)
            val context = if (host) peerNonce + ownNonce else ownNonce + peerNonce
            fun key(direction: Byte): SecretKeySpec {
                val hmac = Mac.getInstance("HmacSHA256")
                hmac.init(SecretKeySpec(secret, "HmacSHA256"))
                return SecretKeySpec(hmac.doFinal(context + direction), "AES")
            }
            val fromHost = key(1)
            val toHost = key(2)
            val link = if (host) AssistLink(socket, input, output, fromHost, toHost)
            else AssistLink(socket, input, output, toHost, fromHost)
            // Older peers send empty handshake payloads and only understand 960px and BACK.
            val capabilities = byteArrayOf(2)
            if (!host) link.send(AUTH, capabilities)
            val reply = link.read()
            if (reply.type != (if (host) AUTH else WAIT)) throw IOException("Invalid authentication")
            link.streaming = reply.data.contentEquals(capabilities)
            link.enhanced = link.streaming || (host && reply.data.contentEquals(byteArrayOf(1)))
            if (host) link.send(WAIT, if (link.streaming) capabilities else byteArrayOf(1))
            socket.soTimeout = TIMEOUT_MS
            return link
        }

        private fun fresh(size: Int) = ByteArray(size).also(random::nextBytes)

        private fun crypt(mode: Int, key: SecretKeySpec, counter: Long, data: ByteArray): ByteArray =
            Cipher.getInstance("AES/GCM/NoPadding").run {
                val nonce = ByteBuffer.allocate(12).putInt(0).putLong(counter).array()
                init(mode, key, GCMParameterSpec(128, nonce))
                doFinal(data)
            }
    }
}
