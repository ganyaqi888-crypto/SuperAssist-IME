package com.kingzcheung.xime.clipboard

/** Shared attachments are a view of the archive, never new clipboard capture events. */
internal fun mergeSharedClipboardImages(local: List<ClipboardImage>, shared: List<ClipboardImage>,
    pinned: Set<String>, hidden: Set<String>): List<ClipboardImage> {
    val candidates = (local + shared).filterNot { it.uri in hidden }.distinctBy { it.uri }
    val kept = candidates.filter { "image:${it.uri}" in pinned }
    val hashes = kept.mapNotNullTo(hashSetOf()) { it.sha256 }
    val recent = candidates.filterNot { "image:${it.uri}" in pinned }.sortedByDescending { it.timestamp }
        .filter { it.sha256 == null || hashes.add(it.sha256) }.take(RECENT_CLIPBOARD_IMAGE_LIMIT)
    return (kept + recent).sortedByDescending { it.timestamp }
}
