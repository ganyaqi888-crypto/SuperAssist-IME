package com.kingzcheung.xime.learning

/** Distinguishes real editor changes from repeated selection/clipboard-candidate notifications. */
internal class LearningRefreshGuard {
    private var previousOwner: LearningText? = null
    private var previousConnection: Any? = null
    private var previousEnabled: Boolean? = null

    /** Unknown captures are never considered equal. Connections must be the identical object. */
    fun shouldRefresh(enabled: Boolean, owner: LearningText?, connection: Any?, force: Boolean = false): Boolean {
        val unchanged = owner != null && connection != null && previousEnabled == enabled &&
            previousOwner == owner && previousConnection === connection
        previousEnabled = enabled
        previousOwner = owner
        previousConnection = connection
        return force || !unchanged
    }

    fun clear() {
        previousOwner = null
        previousConnection = null
        previousEnabled = null
    }
}
