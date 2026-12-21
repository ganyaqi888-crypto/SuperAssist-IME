package com.kingzcheung.xime.learning

import android.content.Context


/** Explicit local consent only. Never infer permission from a device identifier. */
internal object DraftConsent {
    private fun prefs(context: Context) = context.getSharedPreferences("device_draft_consent", Context.MODE_PRIVATE)
    fun enabled(context: Context): Boolean = prefs(context).getBoolean(DraftTranslation.KEY, false)

    fun set(context: Context, allowed: Boolean) {
        prefs(context).edit().putBoolean(DraftTranslation.KEY, allowed).apply()
    }
}
