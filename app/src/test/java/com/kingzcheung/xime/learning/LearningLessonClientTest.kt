package com.kingzcheung.xime.learning

import org.json.JSONObject
import org.junit.Assert.*
import org.junit.Test
import java.io.ByteArrayInputStream
import java.io.InputStream

/** Pure JVM checks; no Android settings, credentials, sockets or external API calls. */
class LearningLessonClientTest {
    private fun failure(block: () -> Unit): LearningLessonClient.Failure {
        try { block() } catch (error: LearningLessonClient.Failure) { return error }
        throw AssertionError("Expected a fixed, user-safe failure")
    }

    private fun body(settings: Map<String, String?> = emptyMap()) =
        JSONObject(LearningLessonClient.configuredBody("teacher-model", "A beautiful day.", settings))

    @Test fun endpointAcceptsBaseAndCompletePathWithoutDuplicatingSuffix() {
        assertEquals("https://example.com/v1/chat/completions", LearningLessonClient.endpoint(" https://example.com/v1/ ").toString())
        assertEquals("https://example.com/v1/chat/completions", LearningLessonClient.endpoint("https://example.com/v1/chat/completions/").toString())
        assertEquals("https://example.com:9443/chat/completions", LearningLessonClient.endpoint("https://example.com:9443").toString())
    }

    @Test fun unsafeEndpointsFailWithoutEchoingCredentialOrAddress() {
        listOf("http://example.com", "https://secret@example.com/v1", "https://@example.com/v1",
            "https://example.com/v1?key=secret", "https://example.com/v1?", "https://example.com/v1#secret",
            "https://example.com/v1#", "https://example.com/secret value", "https://example.com\\secret",
            "https://example.com/secret\nvalue", "https:example.com", "https:///example.com",
            "file:///secret", "secret-not-an-address").forEach { endpoint ->
            val error = failure { LearningLessonClient.endpoint(endpoint) }
            assertFalse(error.message.orEmpty().contains("secret"))
            assertFalse(error.message.orEmpty().contains("example.com"))
            assertNull(error.cause)
        }
    }

    @Test fun configuredOrDeclaredHostStillRequiresAuthorization() {
        val endpoint = LearningLessonClient.endpoint("https://private.example/v1")
        val denied = listOf(
            failure { LearningLessonClient.requireAuthorized(endpoint, listOf("private.example"), emptySet(), emptySet()) },
            failure { LearningLessonClient.requireAuthorized(endpoint, emptyList(), emptySet(), setOf("private.example")) },
            failure { LearningLessonClient.requireAuthorized(endpoint, emptyList(), setOf("private.example"), emptySet()) },
        )
        denied.forEach { assertFalse(it.message.orEmpty().contains("private.example")) }
        LearningLessonClient.requireAuthorized(endpoint, listOf("private.example"), setOf("private.example"), emptySet())
        LearningLessonClient.requireAuthorized(endpoint, emptyList(), setOf("private.example"), setOf("private.example"))
    }

    @Test fun dedicatedPromptDoesNotIncludeGlobalPromptOrKeyAndHasNoDefaultTokenBudget() {
        val request = body(mapOf("systemPrompt" to "GLOBAL_PROMPT_SENTINEL", "apiKey" to "KEY_SENTINEL"))
        assertEquals("teacher-model", request.getString("model"))
        assertFalse(request.getBoolean("stream"))
        val messages = request.getJSONArray("messages")
        assertEquals(2, messages.length())
        assertEquals(LearningLesson.SYSTEM_PROMPT, messages.getJSONObject(0).getString("content"))
        assertTrue(messages.getJSONObject(1).getString("content").contains("A beautiful day."))
        assertFalse(request.toString().contains("GLOBAL_PROMPT_SENTINEL"))
        assertFalse(request.toString().contains("KEY_SENTINEL"))
        assertFalse(request.has("max_tokens"))
        assertFalse(request.has("max_completion_tokens"))
    }

    @Test fun providerThinkingFormatsPreserveOnAndOffSemantics() {
        for (mode in listOf("on", "off")) {
            val common = mapOf("thinkingMode" to mode)
            assertEquals(if (mode == "on") "high" else "none", body(common + mapOf("thinkingProtocol" to "reasoning_effort", "reasoningEffort" to "high")).getString("reasoning_effort"))
            assertEquals(if (mode == "on") "enabled" else "disabled", body(common + ("thinkingProtocol" to "thinking")).getJSONObject("thinking").getString("type"))
            assertEquals(mode == "on", body(common + ("thinkingProtocol" to "enable_thinking")).getBoolean("enable_thinking"))
        }
    }

    @Test fun defaultThinkingAddsNoProviderSpecificFields() {
        val request = body(mapOf("thinkingMode" to "default", "thinkingProtocol" to "thinking"))
        assertFalse(request.has("thinking"))
        assertFalse(request.has("reasoning_effort"))
        assertFalse(request.has("enable_thinking"))
    }

    @Test fun invalidThinkingConfigurationFailsBeforeRequestConstruction() {
        failure { body(mapOf("thinkingMode" to "secret")) }
        failure { body(mapOf("thinkingMode" to "on")) }
        failure { body(mapOf("thinkingMode" to "on", "thinkingProtocol" to "secret")) }
        val error = failure { body(mapOf("thinkingMode" to "on", "thinkingProtocol" to "reasoning_effort", "reasoningEffort" to "secret")) }
        assertFalse(error.message.orEmpty().contains("secret"))
    }

    @Test fun selectedTokenFieldIsUsedAndBlankBudgetIsOmitted() {
        assertFalse(body(mapOf("maxTokens" to "  ")).has("max_completion_tokens"))
        for (field in listOf("max_completion_tokens", "max_tokens")) {
            val request = body(mapOf("maxTokens" to "32768", "tokenField" to field))
            assertEquals(32768, request.getInt(field))
            assertFalse(request.has(if (field == "max_tokens") "max_completion_tokens" else "max_tokens"))
        }
        assertEquals(64, body(mapOf("maxTokens" to "64")).getInt("max_completion_tokens"))
    }

    @Test fun invalidTokenBudgetsAndArbitraryFieldNamesCannotAlterRequest() {
        listOf("-1", "63", "32769", "64.5", "not-number").forEach { failure { body(mapOf("maxTokens" to it)) } }
        listOf("messages", "stream", "model", "Authorization").forEach { field ->
            failure { body(mapOf("maxTokens" to "128", "tokenField" to field)) }
        }
    }

    @Test fun timeoutHasStrictFiniteBoundsAndSupportsExistingFractionalSeconds() {
        assertEquals(60000L, LearningLessonClient.timeoutMillis(null))
        assertEquals(60000L, LearningLessonClient.timeoutMillis(" "))
        assertEquals(5000L, LearningLessonClient.timeoutMillis("5"))
        assertEquals(5500L, LearningLessonClient.timeoutMillis("5.5"))
        assertEquals(120000L, LearningLessonClient.timeoutMillis("120"))
        listOf("4.99", "120.01", "-10", "NaN", "Infinity", "bad").forEach { failure { LearningLessonClient.timeoutMillis(it) } }
    }

    @Test fun boundedReaderAllowsExactlyLimitAndPreservesUtf8() {
        val limit = LearningLessonClient.MAX_RESPONSE_BYTES
        assertEquals(limit, LearningLessonClient.readBounded(ByteArrayInputStream(ByteArray(limit) { 65 })).length)
        assertEquals("", LearningLessonClient.readBounded(ByteArrayInputStream(byteArrayOf())))
        assertEquals("讲解 café 🐱", LearningLessonClient.readBounded(ByteArrayInputStream("讲解 café 🐱".toByteArray(Charsets.UTF_8))))
    }

    @Test fun oversizedUnknownLengthStreamStopsAfterLimitPlusOneByte() {
        var bytesRead = 0
        val endless = object : InputStream() {
            override fun read(): Int { bytesRead++; return 65 }
            override fun read(buffer: ByteArray, offset: Int, length: Int): Int {
                buffer.fill(65.toByte(), offset, offset + length)
                bytesRead += length
                return length
            }
        }
        failure { LearningLessonClient.readBounded(endless) }
        assertEquals(LearningLessonClient.MAX_RESPONSE_BYTES + 1, bytesRead)
    }
}
