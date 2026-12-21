package com.kingzcheung.xime.learning

import kotlinx.coroutines.*
import org.junit.Assert.*
import org.junit.Test

class DraftTranslationTest {
    private fun reply(zh: String, en: String) = org.json.JSONObject().put("corrected",zh).put("translation",en).toString()
    private val quote = "你这个价格太低了，我做不了，你再加点，不然没办法合作。"
    private val good = "Your offer is too low for me to accept. Could you raise it a little? Otherwise we won't be able to work together."

    @Test fun directionIgnoresLinksAndEmojiAndShortBrands() {
        assertTrue(DraftTranslation.reverse("Are you able to ship today?"))
        assertTrue(DraftTranslation.reverse("谢谢 Can you please send the updated quotation?"))
        assertFalse(DraftTranslation.reverse("DEPY 的订单什么时候发货？"))
        assertFalse(DraftTranslation.reverse("请确认 https://example.com/invoice [OK] 🐶"))
        assertNull(LearningText("✨123", 4,4,0,0,"","",1).source())
    }

    @Test fun rejectsBothScreenshotsAndPreservesNegation() {
        assertFalse(MessageTranslation.plausible(quote,"The price of my magacy, my own, the recommendation of the more than the low, the reco-or"))
        assertFalse(MessageTranslation.plausible(quote,"I'm a price-or-lower, I've made a lower, more than any, more than any more."))
        assertFalse(MessageTranslation.plausible("今天不能发货。","We can deliver today."))
        assertTrue(MessageTranslation.plausible(quote,good))
        assertTrue(MessageTranslation.plausible("We can't do that.", "我们做不到。",true))
        assertFalse(MessageTranslation.plausible("We can't do that.", "我们能做到。",true))
    }

    @Test fun fullDraftPromptAndNoPhraseOverrides() = runBlocking {
        val text = quote.replace("价格","价各") + "明天聊。"
        var calls = 0
        val answer = DraftTranslation.review(text,false) {
            calls++
            assertEquals(text, it)
            reply(text.replace("价各","价格"),good + " Let's talk tomorrow.")
        }
        assertEquals(1,calls)
        assertEquals(quote+"明天聊。", answer.corrected)
        assertTrue(answer.translation.startsWith(good))
        assertTrue(DraftTranslation.prompt(false).contains("同音字"))
        assertTrue(DraftTranslation.prompt(true).contains("简体中文"))
        assertFalse(DraftTranslation.prompt(false).contains(quote))
    }

    @Test fun pricesPrecisionAndPrivacy() {
        assertTrue(DraftTranslation.safeForCloud(quote))
        assertTrue(DraftTranslation.safeForCloud("Please send 200 units at $12.50 each."))
        assertTrue(DraftTranslation.safeForCloud("今天不能发货，明天可以。".repeat(500)))
        assertFalse(DraftTranslation.safeForCloud("订单完成。".repeat(191) + "验证码为 912648"))
        assertFalse(DraftTranslation.safeForCloud("my password is abc"))
        assertFalse(DraftTranslation.safeForCloud("⟦1⟧"))
        val text = "数量 200，单价 $12.50，定金 20%。"
        assertTrue(MessageTranslation.plausible(text,"200 units at $12.50 each with a 20% deposit."))
        for (bad in listOf("20 units at $12.50 each with a 20% deposit.", "200 units at $1250 each, 20% deposit.", "200 units at 12.50 each with a 20% deposit."))
            assertFalse(MessageTranslation.plausible(text,bad))
    }

    @Test fun failuresKeepOnlyUnverifiedLocalPreview() {
        val original = LearningResult("明天发货", "Ships tomorrow", pending = true)
        assertTrue(original.referenceOnly)
        val failures = listOf(java.net.UnknownHostException("private"), java.net.ConnectException("private"),
            java.net.SocketTimeoutException("private"), javax.net.ssl.SSLException("private"), java.io.EOFException("private"))
        val messages = failures.map { LearningLessonClient.networkFailure(it).message.orEmpty() }
        assertEquals(failures.size, messages.distinct().size)
        for (reason in messages) {
            assertFalse(reason.contains("private"))
            val failed = original.copy(error = reason, pending = false)
            assertTrue(failed.referenceOnly)
            assertFalse(failed.ready)
            assertTrue(failed.english.isEmpty())
            assertFalse(failed.copy(translation = "").referenceOnly)
        }
    }

    @Test fun chineseTargetAndOriginalAudio() = runBlocking {
        val source = "Please check the invoice."
        val translated = "请核对发票。"
        assertEquals(translated,MessageTranslation.translate(source,reverse=true) { translated })
        assertEquals(translated,DraftTranslation.review(source,true) { translated }.translation)
        val result = LearningResult(source, translated, reverse=true, reviewed=true)
        assertEquals(source,result.english)
        assertTrue(result.ready)
        assertFalse(result.copy(pending=true).ready)
        assertFalse(result.copy(error="failed").ready)
    }

    @Test fun protectedLiteralsRoundTripAndMissingMarkersFailClosed() = runBlocking {
        val text = "请确认🙂[微笑]\n请查收https://example.org/"
        val actual = DraftTranslation.review(text,false) {
            assertFalse(it.contains("🙂"))
            assertFalse(it.contains("https"))
            reply(it,it.replace("请确认","Please confirm.").replace("请查收","Please check "))
        }
        assertEquals("Please confirm.🙂[微笑]\nPlease check https://example.org/",actual.translation)
        assertTrue(runCatching { DraftTranslation.review(text,false) { "Please confirm." } }.isFailure)
    }

    @Test fun rejectChangedFactsOrExcessiveRewrite() = runBlocking {
        val input = "这个订单不能降到 10 元。"
        for (bad in listOf("这个订单能降到 10 元。","这个订单不能降到 11 元。","明天记得去买西瓜。")) {
            assertTrue(runCatching { DraftTranslation.review(input,false) {
                reply(bad,"The order can't drop to 10 yuan.")
            } }.isFailure)
        }
    }

    @Test fun rapidChangesDropCancelledAnswers() = runBlocking {
        val published = ArrayList<String>()
        var last: Job? = null
        repeat(500) { i ->
            last?.cancel()
            last = launch(start = CoroutineStart.UNDISPATCHED) {
                val review = DraftTranslation.review("订单 " + i + " 明天发出。", false) { raw ->
                    // Simulate a provider callback that arrives even after cancellation.
                    withContext(NonCancellable) { yield() }
                    reply(raw, "Order " + i + " will ship tomorrow.")
                }
                published.add(review.translation)
            }
        }
        last?.join()
        assertEquals(listOf("Order 499 will ship tomorrow."), published)
    }

    @Test fun lateCorrectionKeepsEveryEarlierParagraph() = runBlocking {
        val input = (1..600).joinToString("\n") { "订单 " + it + " 已发出。" } + "请核对价各。"
        val actual = DraftTranslation.review(input,false) {
            reply(it.replace("价各","价格"),it.replace("订单","Order").replace("已发出。","has shipped.").replace("请核对价各。","Please check the price."))
        }
        assertEquals(input.replace("价各","价格"),actual.corrected)
        assertTrue(actual.translation.endsWith("Please check the price."))
    }

    @Test fun tenThousandSentencesAndCancellation() = runBlocking {
        val text = (1..10000).joinToString("") { "第" + it + "批已发货。🙂" }
        var calls = 0
        val result = DraftTranslation.review(text,false) {
            calls++
            assertTrue(it.length <= 2048)
            reply(it,it.replace("第","Batch ").replace("批已发货。"," shipped."))
        }
        assertEquals((1..10000).toList(),Regex("[0-9]+").findAll(result.translation).map { it.value.toInt() }.toList())
        assertTrue(calls in 50..200)
        assertEquals(10000,Regex("🙂").findAll(result.translation).count())
        var sent = 0
        val task = launch(start=CoroutineStart.UNDISPATCHED) {
            DraftTranslation.review(text,false) { sent++; yield(); "unexpected" }
        }
        task.cancelAndJoin()
        assertEquals(1,sent)
    }
}
