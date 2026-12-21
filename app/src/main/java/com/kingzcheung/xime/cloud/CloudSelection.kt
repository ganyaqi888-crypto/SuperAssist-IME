package com.kingzcheung.xime.cloud

import android.content.Context
import com.kingzcheung.xime.settings.AutomaticSettingsBackup

object CloudSelection {
    const val PREFS = "cloud_provider_local"
    fun initialize(context: Context) {
        val prefs = context.getSharedPreferences(PREFS, 0)
        if (!prefs.getBoolean("explicit_provider_migrated", false)) {
            AutomaticSettingsBackup.setEnabled(context, false)
            context.getSharedPreferences("reply_library", 0).edit().putBoolean("sync", false).commit()
            com.kingzcheung.xime.clipboard.sync.ClipboardRelayChannel.setEnabled(context, false)
            com.kingzcheung.xime.webdav.WebDav.setSyncClipboard(context, false)
            prefs.edit().putString("provider", CloudProvider.NONE.id).putBoolean("explicit_provider_migrated", true).commit()
        }
    }
    fun selected(context: Context) = CloudProvider.parse(context.getSharedPreferences(PREFS, 0).getString("provider", null))
    fun require(context: Context, provider: CloudProvider) {
        check(selected(context) == provider) { "请先在云端与存储中选择${provider.label}；不会自动使用备用网盘" }
    }
    /** Only called by an explicit provider choice. Existing credentials and files remain intact. */
    fun select(context: Context, provider: CloudProvider) {
        if (selected(context) == provider) return
        AutomaticSettingsBackup.setEnabled(context, false)
        com.kingzcheung.xime.clipboard.sync.ClipboardRelayChannel.setEnabled(context, false)
        com.kingzcheung.xime.webdav.WebDav.setSyncClipboard(context, false)
        context.getSharedPreferences("reply_library", 0).edit().putBoolean("sync", false).apply()
        context.getSharedPreferences("clipboard_archive", 0).edit().putBoolean("sync", false).apply()
        context.getSharedPreferences(PREFS, 0).edit().putString("provider", provider.id).commit()
        com.kingzcheung.xime.learning.HabitCloud.accountChanged(context)
    }
}
