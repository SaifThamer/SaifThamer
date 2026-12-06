package com.saif.faceattendance

import android.app.Application
import androidx.appcompat.app.AppCompatDelegate
import androidx.core.os.LocaleListCompat

class FaceAttendanceApp : Application() {
    override fun onCreate() {
        super.onCreate()
        // The interface is Arabic: force Arabic locale (and right-to-left layout)
        // regardless of the device language.
        if (AppCompatDelegate.getApplicationLocales().isEmpty) {
            AppCompatDelegate.setApplicationLocales(LocaleListCompat.forLanguageTags("ar"))
        }
    }
}
