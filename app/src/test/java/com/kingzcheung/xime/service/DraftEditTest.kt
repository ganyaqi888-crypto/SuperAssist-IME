package com.kingzcheung.xime.service

import org.junit.Assert.*
import org.junit.Test

class DraftEditTest {
    @Test fun revalidateSelectionAndUndo() {
        repeat(10000) { i ->
            val source = "🙂原文 $i"
            val edit = DraftEdit(source,2,4,"Rewritten")
            assertTrue(edit.valid(source,true,true))
            assertFalse(edit.valid(source+"!",true,true))
            assertFalse(edit.valid(source,false,true))
            assertFalse(edit.valid(source,true,false))
            assertFalse(edit.copy(start=1).valid(source,true,true))
            val undo = edit.inverse()
            assertTrue(undo.valid("🙂Rewritten $i",true,true))
            assertFalse(undo.valid("🙂Rewritten $i!",true,true))
            assertEquals(edit,undo.inverse())
        }
    }
}