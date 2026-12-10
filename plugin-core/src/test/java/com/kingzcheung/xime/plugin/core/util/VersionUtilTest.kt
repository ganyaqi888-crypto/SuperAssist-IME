package com.kingzcheung.xime.plugin.core.util

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class VersionUtilTest {

    @Test
    fun `fork release uses declared plugin compatibility without changing release version`() {
        val release = "1.0.0"
        assertEquals("1.16.8", VersionUtil.resolveHostVersion(release, "1.16.8"))
        assertEquals("1.0.0", release)
    }

    @Test
    fun `host without declaration retains its package version`() {
        assertEquals("1.16.8", VersionUtil.resolveHostVersion("1.16.8", null))
        assertEquals("1.0.0", VersionUtil.resolveHostVersion("1.0.0", ""))
    }

    @Test
    fun `malformed compatibility declarations fall back and do not bypass minimum`() {
        for (invalid in listOf("unknown", "1.16.8-preview", "1..8", "-1.16.8", "1.2.3.4.5", "999999999999.1", " ")) {
            val host = VersionUtil.resolveHostVersion("1.0.0", invalid)
            assertEquals("1.0.0", host)
            assertFalse(VersionUtil.isHostSupported(host!!, "1.16.8", null))
        }
    }

    @Test
    fun `declared compatibility accepts equal minimum and rejects higher requirements`() {
        val host = VersionUtil.resolveHostVersion("1.0.0", "1.16.8")!!
        assertTrue(VersionUtil.isHostSupported(host, "1.16.8", null))
        assertFalse(VersionUtil.isHostSupported(host, "1.16.9", null))
        assertFalse(VersionUtil.isHostSupported(host, "2.0.0", null))
    }

    @Test
    fun `declared compatibility still respects maximum boundary`() {
        val host = VersionUtil.resolveHostVersion("1.0.0", "1.16.8")!!
        assertTrue(VersionUtil.isHostSupported(host, null, "1.16.8"))
        assertFalse(VersionUtil.isHostSupported(host, null, "1.16.7"))
    }

    @Test
    fun `valid local declaration can stand alone but malformed metadata cannot invent a version`() {
        assertEquals("1.16.8", VersionUtil.resolveHostVersion(null, " 1.16.8 "))
        assertNull(VersionUtil.resolveHostVersion(null, "unknown"))
        assertNull(VersionUtil.resolveHostVersion(null, null))
    }

    @Test
    fun `compare should order versions correctly`() {
        assertTrue(VersionUtil.compare("2.5.0", "2.6.0") < 0)
        assertTrue(VersionUtil.compare("2.6.0", "2.5.0") > 0)
        assertEquals(0, VersionUtil.compare("2.6.0", "2.6.0"))
    }

    @Test
    fun `compare should ignore prerelease suffix`() {
        assertEquals(0, VersionUtil.compare("2.6.0-beta3", "2.6.0"))
        assertTrue(VersionUtil.compare("2.6.0", "2.7.0-alpha") < 0)
    }

    @Test
    fun `compare should handle fewer segments`() {
        assertTrue(VersionUtil.compare("2", "2.6") < 0)
        assertTrue(VersionUtil.compare("2.6.1", "2.6") > 0)
    }

    @Test
    fun `no range should always be supported`() {
        assertTrue(VersionUtil.isHostSupported("2.6.0", null, null))
        assertTrue(VersionUtil.isHostSupported("2.6.0", "", ""))
    }

    @Test
    fun `min range should reject older host`() {
        assertFalse(VersionUtil.isHostSupported("2.5.0", "2.6.0", null))
        assertTrue(VersionUtil.isHostSupported("2.6.0", "2.6.0", null))
        assertTrue(VersionUtil.isHostSupported("2.7.0", "2.6.0", null))
    }

    @Test
    fun `max range should reject newer host`() {
        assertFalse(VersionUtil.isHostSupported("3.0.0", null, "2.9.0"))
        assertTrue(VersionUtil.isHostSupported("2.9.0", null, "2.9.0"))
        assertTrue(VersionUtil.isHostSupported("2.8.0", null, "2.9.0"))
    }

    @Test
    fun `both bounds should reject outside and accept inside`() {
        assertFalse(VersionUtil.isHostSupported("2.5.0", "2.6.0", "2.9.0"))
        assertTrue(VersionUtil.isHostSupported("2.7.0", "2.6.0", "2.9.0"))
        assertFalse(VersionUtil.isHostSupported("3.0.0", "2.6.0", "2.9.0"))
    }
}
