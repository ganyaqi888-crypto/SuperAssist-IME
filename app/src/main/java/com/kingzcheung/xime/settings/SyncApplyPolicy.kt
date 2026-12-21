package com.kingzcheung.xime.settings

import java.security.MessageDigest

/** Plan application separately from the outgoing proposal. A pending local edit is not a new host revision. */
internal object SyncApplyPolicy {
    private fun file(key: String) = key.startsWith("file/")
    private fun digest(value: String): String = java.util.Base64.getEncoder().encodeToString(
        MessageDigest.getInstance("SHA-256").digest(value.toByteArray()))

    fun fileVersions(host: SettingsMap): SettingsMap =
        host.filterKeys(::file).mapValues { digest(it.value) }

    fun desired(local: SettingsMap, proposed: SettingsMap, previous: SettingsMap?,
                previousFiles: SettingsMap, incomingFiles: SettingsMap,
                unchangedRevision: Boolean, reset: Boolean): SettingsMap {
        if (reset || previous == null) return proposed
        if (unchangedRevision) return local
        // Retain device-specific bytes generated during deployment, even if another
        // setting changed on the host. Never suppress a new host file or a reset.
        val keep = proposed.filterKeys { key ->
            file(key) && local[key] == previous[key] && incomingFiles[key] != null &&
                previousFiles[key] == incomingFiles[key]
        }
        if (keep.isEmpty()) return proposed
        return SettingsMerge.apply(proposed, keep.keys.associateWith { local[it].orEmpty() })
    }

    // Local appearance and transient layout commands must never cross devices,
    // including packets queued by versions that used to sync these fields.
    private val deviceKeys = setOf("keyboard_theme", "dark_mode", "keyboard_bg_color",
        "cyime_visual_style", "cyime_key_shape", "cyime_soft_blue_v1",
        "keyboard_opacity", "keyboard_opacity_landscape",
        "custom_keyboard_layout_revision", "custom_keyboard_layout_status")
    fun localOnly(path: String): Boolean {
        if (path.startsWith("file/themes/")) return true
        if (!path.startsWith("kime_settings/")) return false
        val key = path.substringAfter('/')
        return key in deviceKeys || key.startsWith("custom_theme_") || key.startsWith("keyboard_background_") ||
            key.startsWith("frosted_glass_") || key.startsWith("glass_") || key.startsWith("cyime_icon_")
    }
    fun shared(values: SettingsMap): SettingsMap = values.filterKeys { !localOnly(it) }
    fun shared(request: SettingsMerge.Pending) = request.copy(changes = shared(request.changes))

    // Only known built-in file names may appear in a diagnostic. Never emit user-defined names or contents.
    fun kind(key: String): String = when {
        key.startsWith("file/themes/") -> "theme"
        key.endsWith("/custom-keyboard-layouts.json") -> "layout"
        key.startsWith("file/_xime_backup/") -> "scheme-table"
        key in setOf("file/default.custom.yaml", "file/rime_ice.custom.yaml", "file/t9_pinyin.custom.yaml",
            "file/installation.custom.yaml", "file/weasel.custom.yaml") -> key.removePrefix("file/")
        key.endsWith(".schema.yaml") -> "custom-schema"
        else -> "scheme-patch"
    }
}

/** Monotonic time. Either flag is sufficient to keep an incoming change out of a typing session. */
internal class SyncIdleGate(private val now: () -> Long) {
    private var view = false
    private var window = false
    private var notBefore = 0L
    private var queued = false
    @Synchronized fun note(viewOpen: Boolean? = null, shown: Boolean? = null): Boolean {
        if (viewOpen != null) view = viewOpen
        if (shown != null) window = shown
        if (!window && !view) notBefore = now() + QUIET
        return queued && !window && !view
    }
    @Synchronized fun defer(): Boolean {
        if (view || window || now() < notBefore) {
            queued = true
            return true
        }
        queued = false
        return false
    }
    @Synchronized fun hidden() = !view && !window
    companion object { const val QUIET = 8000L }
}
