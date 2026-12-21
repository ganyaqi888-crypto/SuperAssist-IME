package com.kingzcheung.xime.library

/** Caller holds the sync mutex. A durable marker always precedes remote payload deletion.
 * Markers have no user content, survive cleanup, and make deletion win over offline edits.
 */
internal class ClipboardArchiveCleanup(
    private val store: LibraryStore,
    private val markers: Set<String>,
    private val writeMarker: (String) -> Unit,
    private val deleteFile: (String) -> Unit,
) {
    init { store.preserveOffline(markers); store.expire(markers) }
    fun finish() {
        val snapshot=store.all()
        val groups=snapshot.groupBy{it.id}
        val eligible = ClipboardArchivePolicy.expiredIds(snapshot, snapshot.filter(store::isUploaded).map { it.revision }.toSet(),
            store.prefs.getInt("retention_days", 0), store.offlineHashes(), System.currentTimeMillis())
        for(id in (store.expiredIds() + eligible).filter{it in groups}) {
            if(id !in markers) writeMarker(id)
            store.expire(setOf(id))
            val records = groups.getValue(id)
            // Objects are addressed by item ID as well as hash. A fresh copy cannot share a deleted path.
            records.map { "records/${it.revision}.json" }.distinct().forEach(deleteFile)
            records.filter { it.hash.isNotEmpty() }.distinctBy { it.hash }.forEach {
                deleteFile("objects/${store.objectName(it)}")
                deleteFile("objects/${store.objectName(it)}.preview.jpg")
            }
            store.purgeExpired(id)
        }
    }
}
