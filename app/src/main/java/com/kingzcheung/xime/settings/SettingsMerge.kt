package com.kingzcheung.xime.settings

import org.json.JSONObject
import java.util.UUID

/** A missing key is the default. The patch-only empty string denotes removal. */
internal typealias SettingsMap = Map<String, String>

internal object SettingsMerge {
    fun diff(from: SettingsMap, to: SettingsMap): SettingsMap =
        (from.keys + to.keys).filter { from[it] != to[it] }.associateWith { to[it].orEmpty() }
    fun apply(base: SettingsMap, changes: SettingsMap): SettingsMap =
        (base + changes).filterValues { it.isNotEmpty() }

    data class Pending(val token: String, val changes: SettingsMap, val baseVersion: Long)
    data class Plan(val desired: SettingsMap, val request: Pending?, val kept: Set<String>)
    /** Only direct local edits become requests. Host writes and local exceptions are never reflected. */
    fun reconcile(
        previousLocal: SettingsMap, local: SettingsMap, sent: Pending?, host: SettingsMap,
        version: Long, decision: String?, kept: Set<String>, follow: Boolean, reset: Boolean = false
    ): Plan {
        val edited = diff(previousLocal, local)
        val exceptions = if (reset) mutableSetOf() else kept.toMutableSet()
        val waiting = sent?.changes.orEmpty().toMutableMap()
        if (sent != null && (decision == "yes:" + sent.token || decision == "no:" + sent.token)) {
            waiting.clear()
            if (decision.startsWith("no:")) exceptions.addAll(sent.changes.keys)
            else exceptions.removeAll(sent.changes.keys)
        }
        waiting.putAll(edited)
        for (key in edited.keys) exceptions.remove(key)
        // A proposal may have become the host value independently or during a lost acknowledgement.
        val changes = waiting.filter { (k,v) -> host[k].orEmpty() != v }
        val pinned = exceptions + changes.keys
        val desired = if (!follow) local else apply(host, pinned.associateWith { local[it].orEmpty() })
        val pending = when {
            changes.isEmpty() -> null
            sent != null && sent.changes == changes && !decision.orEmpty().endsWith(sent.token) -> sent
            else -> Pending(UUID.randomUUID().toString(), changes, version)
        }
        return Plan(desired, pending, exceptions)
    }

    fun json(map: SettingsMap): JSONObject = JSONObject().apply { map.toSortedMap().forEach { (k,v) -> put(k,v) } }
    fun map(json: JSONObject): SettingsMap {
        require(json.length() <= 10000)
        return json.keys().asSequence().associateWith { k ->
            require(k.length <= 512 && json.get(k) is String)
            json.getString(k)
        }
    }
    fun Pending.encode() = JSONObject().put("token", token).put("changes", json(changes)).put("base", baseVersion)
    fun decode(data: JSONObject) = Pending(UUID.fromString(data.getString("token")).toString(),
        map(data.getJSONObject("changes")), data.getLong("base"))
}
