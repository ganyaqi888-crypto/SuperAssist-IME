package com.kingzcheung.xime.learning

import com.kingzcheung.xime.cloud.BaiduAccount
import com.kingzcheung.xime.cloud.BaiduCloudClient.Entry
import org.junit.Assert.*
import org.junit.Test

class HabitCloudTest {
    @Test fun manualSyncWhileThrottledSurvivesUntilItsOwnPassCompletes() {
        val work = HabitRevisions()
        val t = 17_000L
        val sync = work.current()
        work.complete(sync)
        assertFalse(work.pending())
        work.request() // user enabled an additional sync type or pressed Sync now
        assertEquals(4_000L,HabitTiming.waitMillis(t+1_000L,t,0,5_000L))
        assertTrue(work.pending())
        assertEquals(0L,HabitTiming.waitMillis(t+30_000L,t,0,HabitTiming.MIN_INTERVAL))
        val retry = work.current()
        work.request() // a later edit cannot be acknowledged by the earlier retry
        work.complete(retry)
        assertTrue(work.pending())
        work.complete(work.current())
        assertFalse(work.pending())
    }
    private val self = "0".repeat(32)
    private val a = "a".repeat(32)
    private val b = "b".repeat(32)
    private val empty = HabitFormat.encode(self, HabitFormat.Counts())
    private fun entry(id: String, data: ByteArray, mtime: Long = 0) =
        Entry("$id.json", "/apps/${BaiduAccount.APP_NAME}/Habits-v1/$id.json",
            42L, data.size.toLong(), mtime, false)

    private inner class Cloud : HabitTransfer.Remote {
        val files = linkedMapOf<Entry, ByteArray>()
        val events = mutableListOf<String>()
        var enabled = true
        var account = 1
        var onStep: (String) -> Unit = {}
        var lastBody: ByteArray? = null
        var applied: Map<String, ByteArray>? = null
        var accepted = true
        fun step(name: String) {
            events += name
            onStep(name)
        }
        override fun list(): List<Entry> {
            step("list")
            return files.keys.toList()
        }
        override fun get(entry: Entry): ByteArray {
            step("read:${entry.name}")
            return files.getValue(entry)
        }
        override fun put(path: String, body: ByteArray, createOnly: Boolean) {
            step("put:$path:$createOnly")
            lastBody = body
        }
        fun sync(body: ByteArray? = empty, id: String = self) =
            HabitTransfer.exchange(id, this, { check(enabled && account == 1) }, {
                step("apply")
                if (accepted) applied = it
                accepted
            }, {
                step("outgoing")
                body
            })
    }

    @Test fun newInstallPublishesOneEmptyShardAndNeverTouchesForeignNames() {
        val c = Cloud()
        c.files[entry("unrelated", empty)] = empty
        c.files[entry("A".repeat(32), empty)] = empty
        val result = c.sync()
        assertEquals(HabitTransfer.Result(0, true, true), result)
        assertEquals(listOf("list", "apply", "outgoing", "put:Habits-v1/$self.json:true"), c.events)
        assertArrayEquals(empty, c.lastBody)
        c.files[entry(self, empty)] = empty
        c.lastBody = null
        assertEquals(HabitTransfer.Result(0, false, false), c.sync())
        assertNull(c.lastBody)
    }

    @Test fun readsAllShardsBeforeApplyingAndOnlyOverwritesSelfIgnoringClocks() {
        val c = Cloud()
        val fromA = HabitFormat.encode(a, HabitFormat.Counts())
        val fromB = HabitFormat.encode(b, HabitFormat.Counts())
        c.files[entry(b, fromB, Long.MAX_VALUE)] = fromB
        c.files[entry(a, fromA, Long.MIN_VALUE)] = fromA
        c.files[entry(self, empty, Long.MAX_VALUE)] = empty
        val next = HabitFormat.encode(self, HabitFormat.Counts(mapOf(HabitFormat.Key('d', '的') to 4)))
        assertEquals(HabitTransfer.Result(2, true, false), c.sync(next))
        assertEquals(listOf(a, b), c.applied!!.keys.toList())
        assertEquals(HabitFormat.Counts(), HabitFormat.merge(c.applied!!, self))
        assertEquals(listOf("list", "read:$self.json", "read:$a.json", "read:$b.json",
            "apply", "outgoing", "put:Habits-v1/$self.json:false"), c.events)
        assertArrayEquals(next, c.lastBody)
    }

    @Test fun anyIncompleteDownloadOrBadListingPreservesPreviousState() {
        val peer = entry(b, empty)
        for (bad in listOf(peer.copy(size = HabitTransfer.LIMIT + 1L), peer.copy(size = 0),
            peer.copy(size = 1), peer.copy(directory = true), peer.copy(path = "/Habits-v1/$b.json"),
            peer.copy(path = "/apps/${BaiduAccount.APP_NAME}/Habits-v1/nested/$b.json"),
            entry(a, empty).copy(id = 999L))) {
            val c = Cloud()
            c.files[entry(a, empty)] = empty
            c.files[bad] = empty
            assertTrue(runCatching { c.sync() }.isFailure)
            assertFalse(c.events.contains("apply"))
            assertNull(c.lastBody)
        }
        val c = Cloud()
        c.files[entry(a, empty)] = empty
        c.files[peer] = empty
        c.onStep = { if (it == "read:$b.json") error("interrupted") }
        assertTrue(runCatching { c.sync() }.isFailure)
        assertNull(c.applied)
        assertNull(c.lastBody)
    }

    @Test fun changedAccountOrDisabledDuringAnyStepStopsBeforeNextOperation() {
        for (step in listOf("list", "read:$a.json", "apply", "outgoing")) {
            for (switched in listOf(true, false)) {
                val c = Cloud()
                c.files[entry(a, empty)] = empty
                c.onStep = { if (it == step) { if (switched) c.account++ else c.enabled = false } }
                assertTrue(runCatching { c.sync() }.isFailure)
                assertEquals(step, c.events.last())
                assertNull(c.lastBody)
            }
        }
    }

    @Test fun invalidDeviceIdCannotSelectAPath() {
        for (id in listOf("", "a".repeat(31), "A".repeat(32), "../$a", "0".repeat(33))) {
            val c = Cloud()
            assertTrue(runCatching { c.sync(id = id) }.isFailure)
            assertTrue(c.events.isEmpty())
        }
    }

    @Test fun rejectionOfRemoteOrMissingOrOversizeLocalDataCannotPublish() {
        val c = Cloud()
        c.accepted = false
        assertTrue(runCatching { c.sync() }.isFailure)
        assertFalse(c.events.contains("outgoing"))
        c.accepted = true
        for (body in listOf(null, byteArrayOf(), ByteArray(HabitTransfer.LIMIT + 1),
            "unapproved".toByteArray(), HabitFormat.encode(a, HabitFormat.Counts()))) {
            assertTrue(runCatching { c.sync(body) }.isFailure)
            assertNull(c.lastBody)
        }
        val full = empty + ByteArray(HabitTransfer.LIMIT - empty.size) { 32 }
        assertTrue(c.sync(full).uploaded)
        assertArrayEquals(empty, c.lastBody)
    }

    @Test fun aDifferentDeviceCannotBeOverwrittenAtOurPath() {
        val c = Cloud()
        val wrongOwner = HabitFormat.encode(a, HabitFormat.Counts())
        c.files[entry(self, wrongOwner)] = wrongOwner
        assertTrue(runCatching { c.sync() }.isFailure)
        assertNull(c.applied)
        assertNull(c.lastBody)
    }

    @Test fun boundedDeviceSetIsNeverPartiallyApplied() {
        val c = Cloud()
        for (n in 0..64) c.files[entry(n.toString(16).padStart(32, '0'), empty)] = empty
        assertTrue(runCatching { c.sync() }.isFailure)
        assertNull(c.applied)
        assertEquals(listOf("list"), c.events)
    }
}
