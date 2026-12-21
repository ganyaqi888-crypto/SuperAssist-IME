package com.kingzcheung.xime.library

import java.io.*
import java.nio.ByteBuffer
import java.security.MessageDigest

/** Bounded authenticated frames; ticket and sequence prevent chunk substitution/reordering. */
internal object LanChunks {
    const val LIMIT = 100L * 1024 * 1024
    const val CHUNK = 256 * 1024
    private const val HEADER = 40
    private fun ticket(value: String): ByteArray = value.toByteArray(Charsets.US_ASCII).also {
        require(value.matches(Regex("[a-f0-9]{8}(-[a-f0-9]{4}){3}-[a-f0-9]{12}")))
    }
    fun send(wire: LanWire, out: DataOutputStream, source: InputStream, size: Long, transfer: String, check: () -> Unit = {}) {
        require(size in 1..LIMIT); val id = ticket(transfer)
        var remaining = size; var sequence = 0
        val input = DataInputStream(source)
        while (remaining > 0) {
            check(); val count = minOf(CHUNK.toLong(), remaining).toInt()
            val frame = ByteArray(HEADER + count)
            id.copyInto(frame); ByteBuffer.wrap(frame, 36, 4).putInt(sequence++)
            input.readFully(frame, HEADER, count)
            wire.write(out, frame); remaining -= count
        }
        require(input.read() == -1) { "Attachment changed during transmission" }
    }
    fun receive(wire: LanWire, input: DataInputStream, target: OutputStream, size: Long, hash: String, transfer: String, check: () -> Unit = {}) {
        require(size in 1..LIMIT && hash.matches(Regex("[a-f0-9]{64}")))
        val id = ticket(transfer); val digest = MessageDigest.getInstance("SHA-256")
        var remaining = size; var sequence = 0
        while (remaining > 0) {
            check(); val count = minOf(CHUNK.toLong(), remaining).toInt()
            val frame = wire.read(input, HEADER + count)
            require(frame.size == HEADER + count && frame.copyOfRange(0, 36).contentEquals(id))
            require(ByteBuffer.wrap(frame, 36, 4).int == sequence++)
            target.write(frame, HEADER, count); digest.update(frame, HEADER, count); remaining -= count
        }
        check(); require(digest.digest().joinToString("") { "%02x".format(it) } == hash) { "Attachment checksum mismatch" }
    }
}
