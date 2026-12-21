package com.kingzcheung.xime.learning

import com.kingzcheung.xime.association.PersonalContinuation
import com.kingzcheung.xime.association.TypedPhraseTable
import org.junit.Assert.*
import org.junit.Test

class SharedHabitsTest {
    private val one = "a".repeat(32)
    private val two = "b".repeat(32)
    private val pc = "c".repeat(32)
    private val d = HabitFormat.Key('d','的')
    private fun file(id:String, count:Int) = HabitFormat.encode(id,HabitFormat.Counts(mapOf(d to count)))

    @Test fun twoPhonesAndComputerReachFourAcrossDevicesAndNewPhoneStartsWithSameOrder() {
        val shards = mapOf(one to file(one,1), two to file(two,2), pc to file(pc,1))
        for (self in shards.keys + "e".repeat(32)) {
            val own = shards[self]?.let { HabitFormat.decode(self,it).keys[d] } ?: 0
            val other = HabitFormat.merge(shards - self,self).keys.getValue(d)
            assertEquals(4, own+other)
            assertEquals("的", HabitFormat.choose(mapOf("的" to own),mapOf("的" to other)))
            assertEquals(other, HabitFormat.merge(shards-self,self).keys.getValue(d))
        }
    }
    @Test fun repeatedPullAndRemovingOneDeviceCannotAccumulateOrResurrectVotes() {
        val old = mapOf(one to file(one,4), two to file(two,2))
        repeat(12) { assertEquals(6,HabitFormat.merge(old,pc).keys[d]) }
        assertEquals(2,HabitFormat.merge(old-one,pc).keys[d])
        assertTrue(runCatching { HabitFormat.merge(old,one) }.isFailure)
        assertTrue(runCatching { HabitFormat.merge(mapOf(one to file(two,2)),pc) }.isFailure)
    }
    @Test fun noRawTextOrUnknownCodesAndWordPairsNeverComeFromArbitraryInputs() {
        val model = ShortCodePreference()
        repeat(4) { model.record("d","的"); model.record("p","私"); model.record("3","都") }
        val pairs = SharedHabits.approvedPairs(listOf(
            PersonalContinuation("明天","开会",5), PersonalContinuation("我","个人隐私",8),
            PersonalContinuation("工作","辟谣",5),PersonalContinuation("今天","开会",1)))
        assertEquals(1,pairs.size)
        val wire = HabitFormat.encode(one,HabitFormat.Counts(model.shareable(),pairs))
        assertTrue(wire.all { it.toInt() in 32..126 })
        val round = HabitFormat.decode(one,wire)
        assertEquals(setOf(d,HabitFormat.Key('3','都')),round.keys.keys)
        assertEquals(pairs,round.pairs)
        assertNull(HabitFormat.link("私密","信息"))
        assertEquals("的",HabitFormat.choose(mapOf("都" to 4),mapOf("的" to 4)))
    }
    @Test fun remoteVotesNeverWrittenBackToLocalPhraseHistory() {
        val model = TypedPhraseTable()
        model.record("明天","开会",2)
        val remote = mapOf("明天" to mapOf("出发" to 6))
        repeat(4) {
            val mixed = model.predict("明天",10,remote)
            assertEquals(8L,mixed.observations)
            assertEquals("出发",mixed.words.first().first)
        }
        assertEquals(2L,model.predict("明天").observations)
        assertEquals(1,model.entries().size)
    }
    @Test fun malformedAndOversizeFilesCannotEnterRanking() {
        for (bad in listOf("{}", "[".repeat(10000), String(file(one,4)).replace("30340,4","30340,-1"),
            String(file(one,4)).replace("30340,4","30340,10000001")," ".repeat(262145)))
            assertTrue(runCatching { HabitFormat.decode(one,bad.toByteArray()) }.isFailure)
    }
}
