package com.kingzcheung.xime.ui.menubar

import android.app.Application
import androidx.compose.material3.MaterialTheme
import androidx.compose.runtime.mutableStateOf
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createComposeRule
import kotlinx.coroutines.CompletableDeferred
import org.junit.Assert.*
import org.junit.Rule
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config
import org.robolectric.annotation.LooperMode

@RunWith(RobolectricTestRunner::class)
@Config(sdk=[34],application=Application::class)
@LooperMode(LooperMode.Mode.PAUSED)
class ClipboardManualTranslationTest {
    @get:Rule val rule=createComposeRule()
    @Test fun viewingRecompositionAndChangingCardsDoNotRequestTranslation() {
        val source=mutableStateOf("Hello");var calls=0
        rule.setContent { MaterialTheme { ClipboardChineseTranslation(source.value){calls++;"你好"} } }
        rule.waitForIdle();assertEquals(0,calls)
        rule.runOnIdle { source.value="Another card" };rule.waitForIdle();assertEquals(0,calls)
        rule.onNodeWithTag("clipboard-translation-start").performClick()
        rule.onNodeWithTag("clipboard-translation-result").assertTextEquals("你好")
        rule.runOnIdle { assertEquals(1,calls);source.value="Next card" }
        rule.onNodeWithTag("clipboard-translation-start").assertExists()
        rule.runOnIdle { assertEquals(1,calls) }
    }
    @Test fun requestCanBeCancelledAndDoesNotRestartUntilAnotherClick() {
        var calls=0;var cancelled=0;val gate=CompletableDeferred<String>()
        rule.setContent { MaterialTheme { ClipboardChineseTranslation("Hello"){
            calls++;try{gate.await()}finally{cancelled++}
        } } }
        rule.onNodeWithTag("clipboard-translation-start").performClick()
        rule.onNodeWithTag("clipboard-translation-cancel").performClick()
        rule.onNodeWithTag("clipboard-translation-start").assertExists()
        rule.runOnIdle { assertEquals(1,calls);assertEquals(1,cancelled) }
        rule.onNodeWithTag("clipboard-translation-start").performClick()
        rule.runOnIdle { assertEquals(2,calls);gate.complete("你好") }
        rule.onNodeWithTag("clipboard-translation-result").assertTextEquals("你好")
    }
    @Test fun failedRequestDoesNotRetryUntilClickedAndLeavingCancelsWork() {
        var calls=0;var cancelled=false;val visible=mutableStateOf(true);val gate=CompletableDeferred<String>()
        rule.setContent { MaterialTheme { if(visible.value) ClipboardChineseTranslation("Hello"){
            calls++;if(calls==1)error("synthetic failure")
            try{gate.await()}finally{cancelled=true}
        } } }
        rule.onNodeWithTag("clipboard-translation-start").performClick()
        rule.onNodeWithTag("clipboard-translation-start").assertTextEquals("翻译暂不可用，点击重试")
        rule.runOnIdle { assertEquals(1,calls) }
        rule.onNodeWithTag("clipboard-translation-start").performClick()
        rule.runOnIdle { visible.value=false };rule.waitForIdle()
        rule.runOnIdle { assertEquals(2,calls);assertTrue(cancelled) }
    }
}
