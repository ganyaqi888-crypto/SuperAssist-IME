package com.kingzcheung.xime.library

/** Default is never. Only fully uploaded, unpinned item histories are eligible. */
object ClipboardArchivePolicy {
    val choices = listOf(0, 1, 7, 30, 90)
    fun expiredIds(records: List<LibraryRecord>, uploaded: Set<String>, days: Int,
                   offline: Set<String>, now: Long): Set<String> {
        if(days !in choices || days == 0) return emptySet()
        val cutoff = now - days * 86_400_000L
        return records.groupBy { it.id }.filterValues { versions ->
            versions.all { it.kind != "category" && it.time in 1 until cutoff &&
                it.revision in uploaded && it.hash !in offline }
        }.keys
    }
}
