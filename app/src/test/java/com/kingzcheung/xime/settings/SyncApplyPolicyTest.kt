package com.kingzcheung.xime.settings

import org.junit.Assert.*
import org.junit.Test

class SyncApplyPolicyTest {
    private val key = "file/default.custom.yaml"
    private val local = mapOf(key to "normalized")
    private val host = mapOf(key to "original")
    private val versions = SyncApplyPolicy.fileVersions(host)

    @Test fun pendingIsNotARevision() {
        val edited = local + ("candidate" to "local")
        val request = SettingsMerge.reconcile(local, edited, null, host, 10, null, emptySet(), true).request!!
        repeat(500) {
            val plan = SettingsMerge.reconcile(edited, edited, request, host, 10, null, emptySet(), true)
            assertEquals(request, plan.request)
            assertEquals(edited, SyncApplyPolicy.desired(edited, plan.desired, edited, emptyMap(), versions, true, false))
        }
    }
    @Test fun unrelatedNewVersionDoesNotReplaceGeneratedBytes() {
        val next = host + ("theme" to "different")
        assertEquals(local + ("theme" to "different"), SyncApplyPolicy.desired(local, next, local, versions,
            SyncApplyPolicy.fileVersions(next),false,false))
        val update = mapOf(key to "new")
        assertEquals(update, SyncApplyPolicy.desired(local, update, local, versions,
            SyncApplyPolicy.fileVersions(update),false,false))
        assertEquals(host, SyncApplyPolicy.desired(local, host, local, versions,versions,true,true))
        assertEquals(host, SyncApplyPolicy.desired(local, host, null, emptyMap(),versions,true,false))
    }
    @Test fun themeAndLayoutSignalsRemainLocalEvenForLegacyProposals() {
        val only = listOf("keyboard_theme","keyboard_background_motion_slides","custom_theme_image_veil_light",
            "cyime_icon_linked","cyime_visual_style","dark_mode","frosted_glass_enabled","glass_liquid",
            "keyboard_opacity_landscape","custom_keyboard_layout_revision","custom_keyboard_layout_status")
        val appearance = only.associate { "kime_settings/" + it to "private" } + ("file/themes/photo.jpg" to "bAQ==")
        for (name in only) assertFalse(SharedSettings.allowed("kime_settings",name))
        val shared = host + ("file/_xime_backup/files/custom-keyboard-layouts.json" to "bAQ==")
        val old = SettingsMerge.Pending("request",appearance + shared,4)
        assertEquals(old.copy(changes = shared),SyncApplyPolicy.shared(old))
        assertTrue(SyncApplyPolicy.shared(old.copy(changes = appearance)).changes.isEmpty())
        assertEquals(shared,SyncApplyPolicy.shared(appearance + shared))
        assertTrue(SyncApplyPolicy.shared(appearance.mapValues { "" }).isEmpty())
        assertTrue(runCatching { SharedSettings.validate(mapOf("file/themes/photo.jpg" to "bAQ==")) }.isFailure)
        assertEquals("custom-schema",SyncApplyPolicy.kind("file/personal.schema.yaml"))
    }
    @Test fun hideAndQuicklyReopen() {
        var time = 1000L
        val gate = SyncIdleGate { time }
        assertFalse(gate.defer())
        repeat(2000) {
            gate.note(viewOpen = true)
            assertTrue(gate.defer())
            gate.note(shown = true)
            assertFalse(gate.note(viewOpen = false))
            time += 10000
            assertTrue(gate.defer())
            assertTrue(gate.note(shown = false))
            time += 7999
            assertTrue(gate.defer())
        }
        time++
        assertFalse(gate.defer())
        assertFalse(gate.note(false, false))
    }
}
