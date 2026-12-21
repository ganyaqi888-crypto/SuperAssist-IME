package com.kingzcheung.xime.settings

import android.app.Application
import androidx.test.ext.junit.runners.AndroidJUnit4
import com.kingzcheung.xime.settings.SettingsMerge.encode
import org.junit.Assert.*
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.annotation.Config

@RunWith(AndroidJUnit4::class)
@Config(sdk = [34], application = Application::class)
class SettingsMergeTest {
    private val start = mapOf("a" to "1", "b" to "2")
    private val local = start + ("b" to "3")
    private val master = start + ("a" to "4")
    private val pending = SettingsMerge.reconcile(start,local,null,start,1,null,emptySet(),true).request!!
    private fun plan(now: SettingsMap = local, ack: String? = null, follow: Boolean = true) =
        SettingsMerge.reconcile(local,now,pending,master,2,ack,emptySet(),follow)
    @Test fun staleHostDoesNotUndoPending() {
        assertEquals(local,SettingsMerge.reconcile(local,local,pending,start,1,null,emptySet(),true).desired)
        assertEquals(mapOf("a" to "4","b" to "3"), plan().desired)
        assertEquals(pending, plan().request)
        assertEquals(pending, SettingsMerge.decode(pending.encode()))
    }
    @Test fun hostUpdateIsNotReflectedBack() {
        val result = SettingsMerge.reconcile(start,start,null,master,2,null,emptySet(),true)
        assertEquals(master,result.desired)
        assertNull(result.request)
    }
    @Test fun approvedClearsOnlyMatchingRequest() {
        val approved = master + ("b" to "3")
        val result = SettingsMerge.reconcile(local,local,pending,approved,3,"yes:"+pending.token,emptySet(),true)
        assertEquals(approved,result.desired)
        assertNull(result.request)
        assertEquals(pending,plan(ack="yes:other").request)
        assertEquals(pending,plan(ack="no:other").request)
    }
    @Test fun secondEditSurvivesFirstApproval() {
        val result = plan(local + ("b" to "5"),"yes:"+pending.token)
        assertEquals("5",result.desired["b"])
        assertEquals(mapOf("b" to "5"),result.request!!.changes)
        assertNotEquals(pending.token,result.request!!.token)
    }
    @Test fun rejectionPersistsUntilExplicitReset() {
        val result = plan(ack="no:"+pending.token)
        assertNull(result.request)
        assertEquals(setOf("b"),result.kept)
        fun later(reset:Boolean) = SettingsMerge.reconcile(result.desired,result.desired,null,start,4,null,result.kept,true,reset)
        assertEquals(local,later(false).desired)
        assertNull(later(false).request)
        assertEquals(start,later(true).desired)
    }
    @Test fun offerNeverAppliesHostChanges() {
        assertEquals(local,plan(follow=false).desired)
        assertEquals(local,plan(ack="yes:"+pending.token,follow=false).desired)
        val result = SettingsMerge.reconcile(start,local,null,master,2,null,emptySet(),false)
        assertEquals(local,result.desired)
        assertEquals(mapOf("b" to "3"),result.request!!.changes)
    }
    @Test fun defaultRemovalIsProtectedAndReversible() {
        val result = plan(local - "b")
        assertFalse(result.desired.containsKey("b"))
        assertEquals("",result.request!!.changes["b"])
        assertEquals(start - "b",SettingsMerge.apply(start,result.request!!.changes))
        assertNull(plan(start).request)
    }
    @Test fun secretsAndPrivateDataCannotBecomeOrdinaryChanges() {
        for (key in listOf("incognito_mode","stt_debug_record","stt_remote_typing","clipboard_history","device_name","api_key","user_token","plugin_net_1"))
            assertFalse(SharedSettings.allowed(SharedSettings.MAIN,key))
        assertFalse(SharedSettings.allowed("ai","apiKey"))
        assertFalse(SharedSettings.allowed("sync_membership_v1","role"))
        assertTrue(runCatching { SharedSettings.validate(mapOf("file/../outside.custom.yaml" to "b")) }.isFailure)
    }
}
