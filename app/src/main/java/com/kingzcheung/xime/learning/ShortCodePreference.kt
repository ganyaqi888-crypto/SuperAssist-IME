package com.kingzcheung.xime.learning

import org.json.JSONArray
import org.json.JSONTokener

/**
 * The caller supplies a successful, explicit pick and the raw code before selection.
 * Only a preferred character and bounded counters are retained, without timestamps.
 * The caller must still respect pins, privacy settings and the current candidate list.
 */
class ShortCodePreference {
    private class Slot(var leader: String? = null) {
        // Before promotion: up to eight distinct characters. Afterwards: one challenger.
        val votes = linkedMapOf<String, Int>()
    }

    private val slots = mutableMapOf<String, Slot>()

    /** Returns true for an eligible selection, even when the preferred character stays the same. */
    @Synchronized
    fun record(code: String, word: String): Boolean {
        if (!accepts(code, word)) return false
        val slot = slots.getOrPut(code) { Slot() }
        val votes = slot.votes
        if (slot.leader != null) {
            // Only consecutive changes for this same code can displace a settled choice.
            if (word !in votes) votes.clear()
            if (word == slot.leader) return true
        } else if (word !in votes && votes.size == MAX_WORDS) {
            // Ties evict the earliest inserted item. Encoding preserves that order.
            votes.remove(votes.entries.minBy { it.value }.key)
        }
        val count = (votes[word] ?: 0) + 1
        // Every other pending count is at most three, so the fourth vote leads.
        if (count == THRESHOLD) {
            slot.leader = word
            votes.clear()
        } else {
            votes[word] = count
        }
        return true
    }

    @Synchronized
    fun preferred(code: String): String? = slots[code]?.leader

    // Choosing the leader again still matters when it cancels a challenger's streak.
    @Synchronized
    internal fun isSettled(code: String, word: String): Boolean {
        val slot = slots[code] ?: return false
        return slot.leader == word && slot.votes.isEmpty()
    }

    /** A settled choice contributes a quorum. Pending challengers stay below a quorum. */
    @Synchronized
    internal fun ballot(code: String): Map<String, Int> {
        val slot = slots[code] ?: return emptyMap()
        return slot.votes.toMutableMap().apply { slot.leader?.let { put(it, THRESHOLD) } }
    }

    @Synchronized
    internal fun shareable(): Map<HabitFormat.Key, Int> = buildMap {
        for (code in slots.keys) for ((word, count) in ballot(code)) {
            val key = HabitFormat.key(code, word) ?: continue
            put(key, count)
        }
    }

    /** Only one slot is needed to undo a just-committed candidate, even on promotion. */
    @Synchronized
    internal fun checkpoint(code: String): () -> Unit {
        val before = slots[code]?.let { slot -> Slot(slot.leader).also { it.votes.putAll(slot.votes) } }
        return {
            synchronized(this) {
                if (before == null) slots.remove(code) else slots[code] = before
            }
        }
    }

    @Synchronized
    fun forget(code: String, word: String): Boolean {
        val slot = slots[code] ?: return false
        if (slot.leader == word) slot.leader = null
        else if (slot.votes.remove(word) == null) return false
        if (slot.leader == null && slot.votes.isEmpty()) slots.remove(code)
        return true
    }

    @Synchronized
    fun clear() = slots.clear()

    // [version, [code, leader-or-empty, [word, votes], ...], ...]
    @Synchronized
    fun encode(): String {
        val rows = JSONArray().put(VERSION)
        for ((code, slot) in slots.toSortedMap()) {
            val row = JSONArray().put(code).put(slot.leader.orEmpty())
            for ((word, count) in slot.votes) row.put(JSONArray().put(word).put(count))
            rows.put(row)
        }
        return rows.toString()
    }

    companion object {
        private const val VERSION = 1
        private const val THRESHOLD = 4
        private const val MAX_WORDS = 8
        private const val MAX_CODES = 26 + 8

        private fun validCode(code: String): Boolean =
            code.length == 1 && (code[0] in 'a'..'z' || code[0] in '2'..'9')

        fun accepts(code: String, word: String): Boolean {
            if (!validCode(code) || word.length !in 1..2) return false
            val cp = Character.codePointAt(word, 0)
            if (Character.charCount(cp) != word.length) return false
            return when (cp) {
                0x3007, in 0x3400..0x4DBF, in 0x4E00..0x9FFF,
                in 0xF900..0xFA6D, in 0xFA70..0xFAD9,
                in 0x20000..0x2A6DF, in 0x2A700..0x2B73F, in 0x2B740..0x2B81D,
                in 0x2B820..0x2CEA1, in 0x2CEB0..0x2EBE0, in 0x2EBF0..0x2EE5D,
                in 0x2F800..0x2FA1D, in 0x30000..0x3134A, in 0x31350..0x33479 -> true
                else -> false
            }
        }

        /** Reject the whole snapshot on bad input. No partially decoded state escapes. */
        fun decode(json: String): ShortCodePreference {
            require(json.length in 3..24576)
            // No valid code or character contains a bracket. Reject excessive nesting
            // before handing a potentially damaged string to the recursive JSON parser.
            var depth = 0
            for (ch in json) {
                when (ch) {
                    '[' -> depth++
                    ']' -> depth--
                    '{', '}', '\u0000' -> throw IllegalArgumentException("Invalid preference data")
                }
                require(depth in 0..3)
            }
            require(depth == 0)
            val input = JSONTokener(json)
            val rows = input.nextValue() as JSONArray
            require(input.nextClean() == '\u0000' && rows.length() in 1..(MAX_CODES + 1))
            require(rows.get(0) == VERSION)
            val result = ShortCodePreference()
            for (i in 1 until rows.length()) {
                val row = rows.getJSONArray(i)
                require(row.length() in 2..(MAX_WORDS + 2))
                val code = row.get(0) as String
                val leader = (row.get(1) as String).takeIf { it.isNotEmpty() }
                require(validCode(code) && code !in result.slots)
                require(leader == null || (accepts(code, leader) && row.length() <= 3))
                val slot = Slot(leader)
                for (j in 2 until row.length()) {
                    val item = row.getJSONArray(j)
                    require(item.length() == 2)
                    val word = item.get(0) as String
                    val count = item.get(1) as Int
                    require(accepts(code, word) && word != leader && word !in slot.votes)
                    require(count in 1 until THRESHOLD)
                    slot.votes[word] = count
                }
                require(leader != null || slot.votes.isNotEmpty())
                result.slots[code] = slot
            }
            return result
        }
    }
}
