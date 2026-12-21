package com.kingzcheung.xime.learning

import com.kingzcheung.xime.cloud.BaiduAccount
import com.kingzcheung.xime.cloud.BaiduCloudClient
import java.io.File
import java.util.concurrent.CountDownLatch
import java.util.concurrent.Executors
import java.util.concurrent.TimeUnit
import org.junit.Assert.*
import org.junit.Test

class PhraseSharingTest {
    private val table = File("src/learning/assets/habits/phrase-v1.tsv").readBytes()
    private val book = PhraseBook(table)
    private val a="a".repeat(32)
    private val b="b".repeat(32)
    private val c="c".repeat(32)
    private val now=1000L
    private class Memory : HabitTransfer.Remote {
        val items=mutableMapOf<String,ByteArray>()
        var puts=0
        override fun list()=items.map{(id,bytes) ->
            BaiduCloudClient.Entry("$id.json","/apps/"+BaiduAccount.APP_NAME+"/Phrases-v1/$id.json",1L,bytes.size.toLong(),0,false)
        }
        override fun get(entry:BaiduCloudClient.Entry)=items.getValue(entry.name.substringBefore("."))
        override fun put(path:String,body:ByteArray,createOnly:Boolean) {
            require(path.startsWith("Phrases-v1/"))
            val id=path.substringAfter("/").removeSuffix(".json")
            check(createOnly == (id !in items))
            items[id]=body
            puts++
        }
    }
    @Test fun reopeningAProfileReadsAllQueuedSavesBeforeLearningMore() {
        val writer=Executors.newSingleThreadExecutor()
        val reader=Executors.newSingleThreadExecutor()
        val gate=CountDownLatch(1)
        val reading=CountDownLatch(1)
        try {
            val disk=PhraseDisk(writer)
            var snapshot=PhraseBallot(book).save(a)
            val old=PhraseBallot(book)
            repeat(2){ old.edit("bd","本地",false,now) }
            disk.execute {
                check(gate.await(10,TimeUnit.SECONDS))
                snapshot=old.save(a)
            }
            val reopened=PhraseBallot(book)
            val job=reader.submit {
                reading.countDown()
                disk.readAfterWrites { reopened.restore(a,snapshot) }
            }
            assertTrue(reading.await(5,TimeUnit.SECONDS))
            assertFalse(job.isDone)
            gate.countDown()
            job.get(10,TimeUnit.SECONDS)
            repeat(2){ reopened.edit("anniu","按钮",false,now) }
            assertEquals(listOf(2,105),book.parse(a,reopened.outgoing(a)))
        } finally {
            gate.countDown()
            writer.shutdownNow()
            reader.shutdownNow()
        }
    }
    @Test fun exactMembershipOnlyAndCanonicalWire() {
        assertEquals(4,book.id("anpaifahuo","安排发货"))
        assertEquals(4,book.id("2672432486","安排发货"))
        assertNull(book.id("anpaifahuo","安排发货了"))
        assertNull(book.id("bd","姓名"))
        assertNull(book.id("AJ","按键"))
        fun reject(block:()->Unit) { assertTrue(runCatching{block()}.isFailure) }
        val bytes=book.packet(a,listOf(0,2,4,105))
        assertFalse(String(bytes).contains("安排"))
        assertFalse(String(bytes).contains("anpai"))
        reject { book.parse(b,bytes) }
        reject { book.parse(a,bytes+byteArrayOf(10)) }
        reject { book.packet(a,listOf(0,0)) }
        reject { book.packet(a,listOf(105,106)) }
        reject { book.packet(a,listOf(-1)) }
        reject { book.packet(a,listOf(4808)) }
        reject { PhraseBook(table+1.toByte()) }
        reject { book.parse(a,ByteArray(32769)) }
    }
    @Test fun writesOnlyConfirmedAndHandlesUndoAcrossRestarts() {
        val profile=PhraseBallot(book)
        val first=profile.edit("bd","本地",false,now)!!
        assertEquals("本地",profile.preferred("bd",now))
        assertTrue(book.parse(a,profile.outgoing(a)).isEmpty())
        val second=profile.edit("bd","本地",false,now)!!
        assertFalse(first())
        assertEquals(listOf(105),book.parse(a,profile.outgoing(a)))
        assertTrue(second())
        assertFalse(second())
        val restored=PhraseBallot(book)
        restored.restore(a,profile.save(a))
        restored.edit("bd","本地",false,now)
        restored.edit("bd","表单",false,now)
        assertEquals("本地",restored.preferred("bd",now))
        restored.edit("bd","表单",false,now)
        assertEquals("表单",restored.preferred("bd",now))
        restored.edit("bd","表单",true,now)
        assertNull(restored.preferred("bd",now))
    }
    @Test fun expiryConflictsAndNoFeedback() {
        val profile=PhraseBallot(book)
        profile.apply(listOf(listOf(105),listOf(106)),now)
        assertNull(profile.preferred("bd",now))
        profile.apply(listOf(listOf(105,4).sorted()),now)
        assertEquals("本地",profile.preferred("bd",now))
        assertEquals("安排发货",profile.preferred("2672432486",now))
        assertNull(profile.preferred("bd",now+604800001L))
        assertNull(profile.preferred("bd",now-1))
        assertNull(profile.edit("bd","本地",false,now))
        assertTrue(book.parse(a,profile.outgoing(a)).isEmpty())
        profile.edit("bd","表单",false,now)
        assertEquals("表单",profile.preferred("bd",now))
    }
    @Test fun everyAllowedPairAndNumericCollisionMatchesFullProjection() {
        val profile=PhraseBallot(book)
        val ids=(0 until 4808).distinctBy(book::spelling)
        assertEquals(4719,ids.size)
        val digits="22233344455566677778889999"
        fun t9(code:String) = code.map { digits[it-'a'] }.joinToString("")
        val expected=book.choices(listOf(ids))
        for (i in 0 until 4808) {
            assertEquals(i,book.id(book.spelling(i),book.word(i)))
            assertFalse(SensitiveLearning.blocked(book.word(i)))
        }
        ids.forEach { i -> repeat(2) { assertNotNull(profile.edit(book.spelling(i),book.word(i),false,now)) } }
        val restored=PhraseBallot(book)
        restored.restore(a,profile.save(a))
        for (i in ids) {
            val code=book.spelling(i)
            for (key in listOf(code,t9(code))) {
                val word=expected[key]?.let(book::word)
                assertEquals(word,profile.preferred(key,now))
                assertEquals(word,restored.preferred(key,now))
            }
        }
        assertEquals(ids,book.parse(a,profile.outgoing(a)))
        ids.forEach { i -> assertNotNull(profile.edit(book.spelling(i),book.word(i),true,now)) }
        assertTrue(book.parse(a,profile.outgoing(a)).isEmpty())
        ids.forEach { assertNull(profile.preferred(t9(book.spelling(it)),now)) }
    }
    @Test fun exchangeFailsClosed() {
        val m=Memory()
        val own=book.packet(a,listOf(2))
        m.items[a]=own
        assertTrue(PhraseTransfer.run(book,a,m,{},{error("must not upload")},{false}).isEmpty())
        m.items[b]=own
        assertTrue(runCatching{PhraseTransfer.run(book,a,m,{},{own},{true})}.isFailure)
        m.items[b]=book.packet(b,listOf(4))
        var ticks=0
        assertTrue(runCatching{PhraseTransfer.run(book,a,m,{check(++ticks<4)},{own},{true})}.isFailure)
        assertEquals(0,m.puts)
        assertArrayEquals(own,m.items[a])
    }
    @Test fun missingLocalBallotStillReadsValidPeersAndRejectsInvalidOnes() {
        val remote=Memory()
        val original=book.packet(a,listOf(105))
        remote.items[a]=original
        remote.items[b]=book.packet(b,listOf(4))
        remote.items[c]=book.packet(c,listOf(2))
        fun receive() = PhraseTransfer.run(book,a,remote,{},{error("no local snapshot")},{false})
        val peers=receive()
        assertEquals(listOf(listOf(4),listOf(2)),peers)
        val profile=PhraseBallot(book)
        profile.apply(peers,now)
        assertNull(profile.preferred("bd",now))
        assertEquals("安排发货",profile.preferred("2672432486",now))
        remote.items[c]=original
        assertTrue(runCatching { receive() }.isFailure)
        assertEquals(0,remote.puts)
        assertArrayEquals(original,remote.items[a])
    }
    @Test fun offlineReplacementThenForgetCannotReviveOlderSynonym() {
        val remote=Memory()
        val profile=PhraseBallot(book)
        fun publish():List<Int> {
            val disk=profile.save(a)
            val restored=PhraseBallot(book)
            restored.restore(a,disk)
            val saved=restored.snapshot(a)
            PhraseTransfer.run(book,a,remote,{},{saved.outgoing},{true},{saved.withdrawn})
            return book.parse(a,remote.items.getValue(a))
        }
        repeat(2) {
            assertNotNull(profile.edit("anniu","按钮",false,now))
            assertNotNull(profile.edit("bd","本地",false,now))
        }
        assertEquals(listOf(2,105),publish())
        assertNotNull(profile.edit("bd","本地",true,now))
        repeat(2) { assertNotNull(profile.edit("bd","表单",false,now)) }
        val restoreB=profile.edit("bd","表单",true,now)!!
        assertEquals(listOf(2),publish())
        assertEquals(listOf(2),publish())
        assertEquals(2,remote.puts)
        assertTrue(restoreB())
        assertEquals(listOf(2,106),publish())
    }
    @Test fun lostFileDoesNotBecomeACloudDeleteEvenWhenRecreated() {
        val remote=Memory()
        remote.items[a]=book.packet(a,listOf(105,1723))
        val fresh=PhraseBallot(book)
        fun publish(p:PhraseBallot) {
            val saved=p.snapshot(a)
            val copy=PhraseBallot(book)
            copy.restore(a,saved.disk)
            val ready=copy.snapshot(a)
            PhraseTransfer.run(book,a,remote,{},{ready.outgoing},{true},{ready.withdrawn})
        }
        fresh.edit("anniu","按钮",false,now)
        publish(fresh)
        assertEquals(0,remote.puts)
        fresh.edit("anniu","按钮",false,now)
        publish(fresh)
        assertEquals(listOf(2,105,1723),book.parse(a,remote.items.getValue(a)))
        repeat(2) { fresh.edit("bd","表单",false,now) }
        publish(fresh)
        assertEquals(listOf(2,106,1723),book.parse(a,remote.items.getValue(a)))
        fresh.edit("bd","表单",true,now)
        publish(fresh)
        assertEquals(listOf(2,1723),book.parse(a,remote.items.getValue(a)))
        fresh.edit("anpaifahuo","安排发货",false,now)
        val undo=fresh.edit("anpaifahuo","安排发货",false,now)!!
        publish(fresh)
        assertTrue(undo())
        publish(fresh)
        assertEquals(listOf(2,1723),book.parse(a,remote.items.getValue(a)))
    }
    @Test fun desktopAlphabetAndNumericPhonesRoundTrip() {
        val lab=File("build/cyime-interop")
        val pc=File(lab,"desktop-phrases.json").takeIf{it.isFile}?.readBytes()?:book.packet(c,listOf(105))
        val m=Memory()
        m.items[c]=pc
        fun sync(id:String,p:PhraseBallot){
            p.apply(PhraseTransfer.run(book,id,m,{},{p.outgoing(id)},{true}),now)
        }
        val first=PhraseBallot(book);val second=PhraseBallot(book)
        repeat(2){ first.edit("2672432486","安排发货",false,now) }
        repeat(2){ first.edit("jishu","计数",false,now) }
        repeat(2){ second.edit("anniu","按钮",false,now) }
        sync(a,first);sync(b,second);sync(a,first)
        assertEquals("本地",first.preferred("bd",now))
        assertEquals("按钮",first.preferred("anniu",now))
        assertEquals("安排发货",second.preferred("anpaifahuo",now))
        assertEquals("本地",second.preferred("bd",now))
        assertEquals(2,m.puts)
        assertEquals("计数",second.preferred("jishu",now))
        assertEquals(listOf(4,1723),book.parse(a,m.items.getValue(a)))
        assertEquals(listOf(2),book.parse(b,m.items.getValue(b)))
        if (lab.isDirectory) {
            File(lab,"phone-a-phrases.json").writeBytes(m.items.getValue(a))
            File(lab,"phone-b-phrases.json").writeBytes(m.items.getValue(b))
        }
    }
}
