package com.kingzcheung.xime.cloud

import org.junit.Assert.*
import org.junit.Test
import okhttp3.HttpUrl.Companion.toHttpUrl

class BaiduCloudBoundaryTest {
    @Test fun downloadRejectsForeignOrCleartextDestinations() {
        assertTrue(BaiduCloudClient.trusted("https://d.pcs.baidu.com/file".toHttpUrl()))
        assertTrue(BaiduCloudClient.trusted("https://d11.baidupcs.com/file".toHttpUrl()))
        for (address in listOf("http://pan.baidu.com/file", "https://baidu.com.attacker.invalid/file", "https://notbaidu.com/file", "https://user@pan.baidu.com/file", "https://pan.baidu.com:444/file")) {
            assertFalse(address, BaiduCloudClient.trusted(address.toHttpUrl()))
        }
    }
    @Test fun boundedDownloadsRejectOverflowEvenWithoutContentLength() {
        assertArrayEquals(byteArrayOf(1,2,3), byteArrayOf(1,2,3).inputStream().readCloudBytes(3))
        try { byteArrayOf(1,2,3,4).inputStream().readCloudBytes(3); fail("overflow accepted") }
        catch (_: IllegalArgumentException) { }
    }
}
