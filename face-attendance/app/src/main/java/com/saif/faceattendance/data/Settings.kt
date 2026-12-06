package com.saif.faceattendance.data

import android.content.Context

/** User-adjustable recognition settings. */
class Settings(context: Context) {
    private val prefs = context.applicationContext
        .getSharedPreferences("settings", Context.MODE_PRIVATE)

    /** Minimum cosine similarity (0..1) to accept a face as a match. */
    var matchThreshold: Float
        get() = prefs.getFloat(KEY_THRESHOLD, DEFAULT_THRESHOLD)
        set(value) = prefs.edit().putFloat(KEY_THRESHOLD, value).apply()

    /** Require the person to blink before attendance is accepted (blocks printed photos). */
    var requireBlink: Boolean
        get() = prefs.getBoolean(KEY_BLINK, true)
        set(value) = prefs.edit().putBoolean(KEY_BLINK, value).apply()

    companion object {
        const val DEFAULT_THRESHOLD = 0.70f
        private const val KEY_THRESHOLD = "match_threshold"
        private const val KEY_BLINK = "require_blink"
    }
}
