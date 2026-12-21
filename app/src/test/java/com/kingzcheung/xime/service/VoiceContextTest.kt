package com.kingzcheung.xime.service

import java.io.File
import java.util.zip.GZIPInputStream
import org.junit.Assert.*
import org.junit.Test

class VoiceContextTest {
    private val index = VoiceContext { when(it) {
        '货','祸','获' -> "huò"
        '好','号' -> "hao"
        '是','市' -> "shi"
        else -> null
    } }
    @Test fun correctOnlyUnambiguousInteriorAcrossPauses() {
        index.add("马上发货给您",true)
        assertEquals("马上发 货给您",index.correct("马上发 祸给您"))
        assertEquals("马上发号给您",index.correct("马上发号给您"))
        assertEquals("马上发祸",index.correct("马上发祸"))
        val long = "马上发祸给您。".repeat(1000)
        assertEquals(long.replace('祸','货'),index.correct(long))
        index.add("马上发获给您",true)
        assertEquals("马上发祸给您",index.correct("马上发祸给您"))
    }
    @Test fun protectObservedPhrasesAndNegation() {
        index.add("马上发货给您",true)
        index.add("发祸给您",false)
        assertEquals("马上发祸给您",index.correct("马上发祸给您"))
        index.add("他在市里",true)
        assertEquals("他在是里",index.correct("他在是里"))
    }
    @Test fun packagedCorpus() {
        val corpus = File("../../build-support/learning-prebuilt/assets/association/lccc-base-v1.bin")
        org.junit.Assume.assumeTrue(corpus.isFile)
        val readings = File("src/main/assets/handwriting/hanzi_pinyin.tsv").bufferedReader()
            .useLines(com.kingzcheung.xime.handwriting.HanziPinyin::parse)
        val real = VoiceContext { readings.lookup(it.code) }
        GZIPInputStream(corpus.inputStream()).bufferedReader().useLines(real::load)
        assertEquals("准备好了", real.correct("准备号了"))
    }
}