package com.kingzcheung.xime.learning

import java.security.MessageDigest

/** Immutable vocabulary on both platforms. A number is only meaningful for this exact revision. */
internal class PhraseBook(raw: ByteArray) {
    companion object {
        const val TABLE = "692a6a80f76e1f8bdc6ad5704104704b56094091b446a06d464ba1df9515c4a7"
        const val ASSET = "habits/phrase-v1.tsv"
        const val MAX = 32768
        const val FOLDER = "Phrases-v1"
        private const val T9 = "22233344455566677778889999"
        private fun digits(code: String) = buildString { for (c in code) append(T9[c - 'a']) }
    }

    private val codes: List<String>
    private val words: List<String>
    private val numericKeys: Map<String, List<String>>
    private val ids = hashMapOf<Pair<String, String>, Int>()
    init {
        val sha = MessageDigest.getInstance("SHA-256").digest(raw).joinToString("") { "%02x".format(it) }
        require(sha == TABLE)
        val pairs = raw.toString(Charsets.UTF_8).trimEnd('\n').lines()
        require(pairs.size == 4808)
        codes = pairs.map { it.substringBefore('\t') }
        words = pairs.map { it.substringAfter('\t') }
        numericKeys = codes.distinct().groupBy(::digits)
        for (i in codes.indices) {
            ids[codes[i] to words[i]] = i
            val key = digits(codes[i]) to words[i]
            ids[key] = if (key in ids) -1 else i // ambiguous T9 abbreviation, do not record it
        }
    }
    fun id(code: String, word: String): Int? = ids[code to word]?.takeIf { it >= 0 }
    fun spelling(i: Int) = codes[i]
    fun word(i: Int) = words[i]
    // Recompute only this keypad bucket on a tap, even for a fully trained dictionary.
    fun refreshKeypad(changed: String, original: Map<String,Int>, numeric: MutableMap<String,Int>) {
        val d = digits(changed)
        var winner: Int? = null
        for (k in numericKeys.getValue(d)) {
            val i = original[k] ?: continue
            if (winner != null || id(d, words[i]) != i) {
                numeric[d] = -1
                return
            }
            winner = i
        }
        if (winner == null) numeric.remove(d) else numeric[d] = winner
    }
    fun packet(owner: String, values: Collection<Int>): ByteArray {
        require(HabitTransfer.validId(owner) && values.size <= 4719)
        val sorted = values.sorted()
        var prev = ""
        for (i in sorted) {
            require(i in codes.indices && codes[i] != prev)
            prev = codes[i]
        }
        return ("{\"v\":1,\"id\":\""+owner+"\",\"table\":\""+TABLE+"\",\"choices\":["+
            sorted.joinToString(",")+"]}").toByteArray(Charsets.US_ASCII)
    }
    fun parse(owner: String, bytes: ByteArray): List<Int> {
        require(bytes.size in 1..MAX)
        val content = bytes.toString(Charsets.US_ASCII).substringAfterLast('[').removeSuffix("]}")
        val values = if (content.isEmpty()) emptyList() else content.split(',').map { it.toInt() }
        require(packet(owner, values).contentEquals(bytes))
        return values
    }
    // Different confirmed words for the same key abstain, also for colliding nine-key readings.
    fun choices(peers: Collection<List<Int>>): Map<String, Int> {
        val all = peers.flatten().distinct()
        val winners = all.groupBy { codes[it] }.mapNotNull { (_, list) -> list.singleOrNull() }
        val numeric = all.groupBy { digits(codes[it]) }.mapNotNull { (d, list) ->
            val first = list.first()
            if (list.all { words[it] == words[first] } && id(d, words[first]) == first) d to first else null
        }
        return winners.associateBy { codes[it] } + numeric
    }
}

/** This is independent of the single-key file. No input text, timestamps or user-entered names. */
internal class PhraseBallot(private val book: PhraseBook) {
    private val leaders = mutableMapOf<String, Int>()
    private val pending = mutableMapOf<String, Int>()
    // A missing/recreated local file is not a deletion. Only remember a deliberate
    // withdrawal of a confirmed numeric choice, never a free-form word.
    private val withdrawn = mutableMapOf<String, Int>()
    private val revisions = mutableMapOf<String, Long>()
    private val stableKeypad = mutableMapOf<String, Int>()
    private val provisionalKeypad = mutableMapOf<String, Int>()
    private var remote: Map<String, Int> = emptyMap()
    private var refreshed = 0L
    private fun reindex(key: String) {
        book.refreshKeypad(key,leaders,stableKeypad)
        book.refreshKeypad(key,pending,provisionalKeypad)
    }
    fun outgoing(owner: String) = book.packet(owner, synchronized(this) { leaders.values.toList() })
    data class Saved(val disk: ByteArray, val outgoing: ByteArray, val withdrawn: Set<Int>)
    fun snapshot(owner: String): Saved {
        val (confirmed,partial,deleted) = synchronized(this) {
            Triple(leaders.values.toList(),pending.values.toList(),withdrawn.values.toSet())
        }
        val active = book.packet(owner,confirmed)
        val disk = active + byteArrayOf(10) + book.packet(owner,partial) + byteArrayOf(10) + book.packet(owner,deleted)
        return Saved(disk,active,deleted)
    }
    fun save(owner: String) = snapshot(owner).disk
    @Synchronized fun restore(owner: String, bytes: ByteArray) {
        val i = bytes.indexOf(10)
        require(i > 0 && bytes.size <= PhraseBook.MAX * 3 + 2)
        val j = bytes.lastIndexOf(10)
        val stable = book.parse(owner, bytes.copyOfRange(0, i)).associateBy(book::spelling)
        val partial = book.parse(owner, bytes.copyOfRange(i+1, if(j==i) bytes.size else j)).associateBy(book::spelling)
        val removed = if(j==i) emptyMap() else book.parse(owner,bytes.copyOfRange(j+1,bytes.size)).associateBy(book::spelling)
        require(partial.none { (k, v) -> stable[k] == v } && removed.keys.none { it in stable })
        withdrawn.clear(); withdrawn.putAll(removed)
        leaders.clear(); leaders.putAll(stable)
        pending.clear(); pending.putAll(partial)
        revisions.clear()
        stableKeypad.clear()
        provisionalKeypad.clear()
        for (key in leaders.keys + pending.keys) reindex(key)
    }
    fun apply(peers: Collection<List<Int>>, now: Long) {
        val snapshot=book.choices(peers)
        synchronized(this) { remote = snapshot; refreshed = now }
    }
    private fun peer(code: String, now: Long) = remote[code]?.takeIf { now - refreshed in 0L..604_800_000L }
    @Synchronized fun preferred(code: String, now: Long): String? =
        (leaders[code] ?: stableKeypad[code] ?: pending[code] ?: provisionalKeypad[code] ?: peer(code, now))
            ?.takeIf { it >= 0 }?.let(book::word)
    @Synchronized fun edit(code: String, word: String, forget: Boolean, now: Long): (() -> Boolean)? {
        val i = book.id(code, word) ?: return null
        val key = book.spelling(i)
        val previous = leaders[key]
        val waiting = pending[key]
        val removed = withdrawn[key]
        if (forget) {
            if (i != previous && i != waiting) return null
            if (i == previous) { leaders.remove(key); withdrawn[key]=i }
            if (i == waiting) pending.remove(key)
        } else {
            // A promoted remote winner is never echoed into a second local shard.
            if (previous == null && waiting == null && peer(code, now) == i) return null
            when (i) {
                previous -> if (pending.remove(key) == null) return null
                waiting -> { leaders[key] = i; pending.remove(key); withdrawn.remove(key) }
                else -> pending[key] = i
            }
        }
        val rev = (revisions[key] ?: 0L) + 1
        revisions[key] = rev
        reindex(key)
        return { synchronized(this) {
            if (revisions[key] != rev) false else {
                val reversed = if (previous==null) leaders[key] ?: removed else null
                if (reversed == null) withdrawn.remove(key) else withdrawn[key]=reversed
                if (previous == null) leaders.remove(key) else leaders[key] = previous
                if (waiting == null) pending.remove(key) else pending[key] = waiting
                revisions[key] = rev + 1
                reindex(key)
                true
            }
        } }
    }
}
