package com.kingzcheung.xime.library
import org.junit.Test
import org.junit.Assert.*
class ClipboardTransferPolicyTest {
 @Test fun toggles(){for(sync in listOf(false,true))for(private in listOf(false,true))for(password in listOf(false,true))for(search in listOf(false,true))assertEquals(sync&&!private&&!password&&!search,ClipboardTransferPolicy.allowed(sync,private,password,search))}
 @Test fun defaultNeverCleans(){assertFalse(ClipboardTransferPolicy.cloudMaintenance(listOf(LibraryRecord(kind="text",title="fixture",time=1)),0,emptySet(),2000000000000))}
 @Test fun retentionStillRunsWithLan(){assertTrue(ClipboardTransferPolicy.cloudMaintenance(listOf(LibraryRecord(kind="text",title="fixture",time=1)),1,emptySet(),2000000000000))}
 @Test fun pinnedNotCleaned(){assertFalse(ClipboardTransferPolicy.cloudMaintenance(listOf(LibraryRecord(kind="text",title="fixture",time=1,hash="a".repeat(64))),1,setOf("a".repeat(64)),2000000000000))}
 @Test fun recentNotCleaned(){assertFalse(ClipboardTransferPolicy.cloudMaintenance(listOf(LibraryRecord(kind="text",title="fixture",time=1999999999999)),1,emptySet(),2000000000000))}
}
