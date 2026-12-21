package com.kingzcheung.xime.service

import com.kingzcheung.xime.learning.ShortCodePreference

/** The original engine key and the actual tapped candidate, never the displayed preedit. */
internal class ShortCodePick private constructor(val schema: String, val code: String, val word: String) {
    fun matches(result: TextCommitResult, text: String): Boolean =
        result == TextCommitResult.ACCEPTED_HOST && text == word

    companion object {
        fun capture(schema: String, input: String, remainingDigits: String, word: String): ShortCodePick? {
            if (input.length in 2..24) {
                val valid = when (schema) {
                    "rime_ice" -> input.all { it in 'a'..'z' } && remainingDigits.isEmpty()
                    "t9_pinyin" -> input.all { it in '2'..'9' } && remainingDigits == input
                    else -> false
                }
                return if (valid && com.kingzcheung.xime.learning.ShortCodeMemory.acceptsPhrase(input,word))
                    ShortCodePick(schema,input,word) else null
            }
            if (!ShortCodePreference.accepts(input, word)) return null
            val valid = when (schema) {
                "rime_ice" -> input.single() in 'a'..'z' && remainingDigits.isEmpty()
                "t9_pinyin" -> input.single() in '2'..'9' && remainingDigits == input
                else -> false
            }
            return if (valid) ShortCodePick(schema, input, word) else null
        }
    }
}

/** Orders editor delivery before any learning/cleanup. Rejection has no accepted side effects. */
internal suspend fun PendingCandidateCommit.deliver(
    submit: suspend (String) -> TextCommitResult,
    rejected: suspend (PendingCandidateCommit) -> Unit,
    accepted: suspend (PendingCandidateCommit) -> Unit,
): TextCommitResult {
    check(InputCommandOwner.requireOwner() === owner) { "Commit must retain its original command owner" }
    owner.validate()
    val result = submit(text)
    if (result.accepted) accepted(this) else rejected(this)
    return result
}
