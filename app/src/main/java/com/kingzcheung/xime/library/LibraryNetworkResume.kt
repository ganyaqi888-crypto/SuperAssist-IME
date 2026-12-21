package com.kingzcheung.xime.library

/** Network identity and validation only: cellular and Wi-Fi follow the same policy. */
internal class LibraryNetworkResume {
    private var observed = false
    private var network: String? = null
    @Volatile var ready = false
        private set
    @Synchronized fun startOffline() { if (!observed) { observed = true; network = null; ready = false } }
    @Synchronized fun capabilities(key: String, validated: Boolean): Boolean {
        val wake = observed && validated && (!ready || network != key)
        observed = true; network = key; ready = validated
        return wake
    }
    @Synchronized fun lost(key: String): Boolean {
        if (network != key) return false
        ready = false
        return true
    }
}
