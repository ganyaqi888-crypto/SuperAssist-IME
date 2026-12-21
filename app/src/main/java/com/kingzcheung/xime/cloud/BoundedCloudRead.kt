package com.kingzcheung.xime.cloud

import java.io.InputStream
import java.io.ByteArrayOutputStream

internal fun InputStream.readCloudBytes(limit: Int): ByteArray {
    require(limit > 0)
    val out = ByteArrayOutputStream(minOf(limit, 8192))
    val buffer = ByteArray(8192)
    while (true) {
        val n = read(buffer, 0, minOf(buffer.size, limit - out.size() + 1))
        if (n < 0) return out.toByteArray()
        require(out.size().toLong() + n <= limit) { "云端文件超过大小限制" }
        out.write(buffer, 0, n)
    }
}
