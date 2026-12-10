package com.kingzcheung.xime.settings

import android.content.Context
import android.util.Log
import com.kingzcheung.xime.plugin.core.runtime.PluginManager
import com.kingzcheung.xime.plugin.core.util.VersionUtil

/** Installs the bundled assistant without a second download or touching encrypted user settings. */
internal object BuiltinAiAssistant {
    const val ID = "org.cyime.community.ai_assistant"
    const val VERSION = "0.1.5"
    const val ASSET = "builtin-plugins/ai-assistant.xipk"

    internal fun shouldInstall(installedVersion: String?): Boolean =
        installedVersion == null || VersionUtil.compare(installedVersion, VERSION) < 0

    suspend fun installOrUpdate(context: Context) {
        // Upstream builds may omit community additions. Absence is not an install failure.
        if (context.assets.list("builtin-plugins")?.contains("ai-assistant.xipk") != true) return
        val existing = PluginManager.getAllInstallPlugins().find { it.id == ID }
        if (!shouldInstall(existing?.versionName)) return
        if (!PluginManager.installPluginFromAssets(ASSET, forceOverwrite = existing != null)) {
            Log.e("BuiltinAiAssistant", "内置 AI 全能助手安装失败")
            return
        }
        // Installer updates only its code directory. Same ID keeps plugin_cfg_ID, permissions,
        // disabled state, API credentials, user skills and button placement unchanged.
        if (existing == null && SettingsPreferences.isPluginEnabled(context, ID)) {
            SettingsPreferences.placeNewPluginButtons(context, listOf("$ID:open"))
        }
    }
}
