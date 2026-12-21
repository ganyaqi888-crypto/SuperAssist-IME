package com.kingzcheung.xime.service

import com.kingzcheung.xime.learning.HabitFormat
import com.kingzcheung.xime.learning.ShortCodePreference
import com.kingzcheung.xime.library.LibraryGroups
import com.kingzcheung.xime.library.LibraryRecord
import java.io.File
import java.util.UUID
import org.json.JSONArray
import org.junit.Assert.*
import org.junit.Test

/** Optional bidirectional cross-runtime fixture written only below the local build directory. */
class DesktopInteropTest {
    @Test fun desktopAndTwoSyntheticPhoneProfiles() {
        val lab=File("build/cyime-interop")
        val one="a".repeat(32)
        val two="b".repeat(32)
        val desktop="c".repeat(32)
        val key=HabitFormat.Key('d','都')
        fun phone(id:String,count:Int): ByteArray {
            val profile=ShortCodePreference()
            repeat(count) { assertTrue(profile.record("d","都")) }
            return HabitFormat.encode(id,HabitFormat.Counts(profile.shareable()))
        }
        val first=phone(one,2)
        val second=phone(two,2)
        val total=HabitFormat.merge(mapOf(one to first,two to second),desktop)
        assertEquals(4,total.keys[key])
        val pc=File(lab,"desktop.json").takeIf{it.isFile}?.readBytes()
            ?: HabitFormat.encode(desktop,HabitFormat.Counts(mapOf(key to 2)))
        val menu=CandidateState(inputText="d",isComposing=true,engineRevision=23L,
            candidates=listOf("的","都","多"),candidateComments=listOf("de","dou","duo"))
        for((self,peer) in listOf(one to two,two to one)) {
            val remote=HabitFormat.merge(mapOf(desktop to pc,peer to if(peer==one)first else second),self)
            val selected=HabitFormat.choose(emptyMap(),mapOf("都" to remote.keys.getValue(key)))
            assertEquals("都",selected)
            val ranked=menu.promoteShortCode(requireNotNull(selected)){false}
            assertEquals(listOf("都","的","多"),ranked.candidates)
            assertEquals(1,ranked.candidateActions.first().engineIndex)
            assertEquals("dou",ranked.candidateComments.first())
            assertSame(menu,menu.promoteShortCode("都"){true})
            assertNull(HabitFormat.choose(emptyMap(),mapOf("都" to 3)))
        }
        assertTrue(runCatching { HabitFormat.merge(mapOf(one to first),one) }.isFailure)
        if(File(lab,"desktop.json").isFile) {
            File(lab,"phone-a.json").writeBytes(first)
            File(lab,"phone-b.json").writeBytes(second)
            val data=JSONArray(File(lab,"desktop-groups.json").readText())
            val rows=(0 until data.length()).map { LibraryRecord.parse(data.getJSONObject(it)) }
            val heads=LibraryRecord.heads(rows.reversed())
            assertEquals(8,heads.size)
            val output=JSONArray()
            for(type in LibraryGroups.types) {
                val group=LibraryGroups.active(heads,type).single()
                assertEquals(type,LibraryGroups.scope(group))
                assertEquals("工作",group.title)
                val item=heads.single { it.kind==type }
                assertEquals(group.id,item.category)
                val revised=group.copy(title="归档",revision=UUID.randomUUID().toString(),parents=listOf(group.revision),time=group.time+1)
                output.put(revised.validate().json())
            }
            File(lab,"phone-groups.json").writeText(output.toString())
        }
    }
}
