package com.saif.faceattendance.ui

import android.app.Activity
import android.os.SystemClock
import android.text.InputFilter
import android.view.LayoutInflater
import android.view.View
import android.widget.Toast
import androidx.appcompat.app.AlertDialog
import com.saif.faceattendance.R
import com.saif.faceattendance.data.Settings
import com.saif.faceattendance.databinding.DialogPinBinding
import java.security.MessageDigest
import java.security.SecureRandom

/**
 * Protects the management screens (employees, attendance log, settings) with an admin PIN.
 *
 * The PIN is stored only as a salted SHA-256 hash. The first time a protected screen is
 * opened the admin is asked to create a PIN. Returning to the home screen locks again.
 */
object AdminAuth {

    private const val MIN_LEN = 4
    private const val MAX_LEN = 8
    private const val MAX_ATTEMPTS = 5
    private const val LOCKOUT_MS = 30_000L

    private var unlocked = false
    private var failedAttempts = 0
    private var lockedUntil = 0L

    /** Locks admin access (called when the kiosk/home screen is shown). */
    fun lock() {
        unlocked = false
    }

    /** Runs [onSuccess] once the admin has proved knowledge of the PIN (or created one). */
    fun requireAdmin(activity: Activity, onSuccess: () -> Unit) {
        val settings = Settings(activity)
        when {
            unlocked -> onSuccess()
            !settings.hasAdminPin -> createPin(activity, settings, R.string.pin_create_title) {
                unlocked = true
                onSuccess()
            }
            else -> askPin(activity, settings, onSuccess)
        }
    }

    /** Lets the admin replace the PIN (asks for the current one first unless already unlocked). */
    fun changePin(activity: Activity) {
        val settings = Settings(activity)
        if (!settings.hasAdminPin) {
            createPin(activity, settings, R.string.pin_create_title) {}
            return
        }
        if (unlocked) {
            createPin(activity, settings, R.string.pin_new_title) {
                Toast.makeText(activity, R.string.pin_changed, Toast.LENGTH_SHORT).show()
            }
            return
        }
        askPin(activity, settings) {
            createPin(activity, settings, R.string.pin_new_title) {
                Toast.makeText(activity, R.string.pin_changed, Toast.LENGTH_SHORT).show()
            }
        }
    }

    private fun askPin(activity: Activity, settings: Settings, onSuccess: () -> Unit) {
        val remaining = lockedUntil - SystemClock.elapsedRealtime()
        if (remaining > 0) {
            Toast.makeText(
                activity,
                activity.getString(R.string.pin_locked_out, (remaining / 1000 + 1).toInt()),
                Toast.LENGTH_LONG
            ).show()
            return
        }
        val b = inflate(activity)
        b.pinConfirmLayout.visibility = View.GONE
        val dialog = AlertDialog.Builder(activity)
            .setTitle(R.string.pin_enter_title)
            .setView(b.root)
            .setPositiveButton(R.string.pin_unlock, null)
            .setNegativeButton(R.string.cancel, null)
            .create()
        dialog.setOnShowListener {
            dialog.getButton(AlertDialog.BUTTON_POSITIVE).setOnClickListener {
                val pin = b.pinInput.text?.toString().orEmpty()
                if (verify(settings, pin)) {
                    failedAttempts = 0
                    unlocked = true
                    dialog.dismiss()
                    onSuccess()
                } else {
                    failedAttempts++
                    b.pinInput.text = null
                    if (failedAttempts >= MAX_ATTEMPTS) {
                        failedAttempts = 0
                        lockedUntil = SystemClock.elapsedRealtime() + LOCKOUT_MS
                        dialog.dismiss()
                        Toast.makeText(
                            activity,
                            activity.getString(R.string.pin_locked_out, (LOCKOUT_MS / 1000).toInt()),
                            Toast.LENGTH_LONG
                        ).show()
                    } else {
                        b.pinLayout.error = activity.getString(
                            R.string.pin_wrong, MAX_ATTEMPTS - failedAttempts
                        )
                    }
                }
            }
        }
        dialog.show()
    }

    private fun createPin(activity: Activity, settings: Settings, titleRes: Int, onDone: () -> Unit) {
        val b = inflate(activity)
        b.pinMessage.visibility = View.VISIBLE
        b.pinMessage.setText(R.string.pin_create_message)
        val dialog = AlertDialog.Builder(activity)
            .setTitle(titleRes)
            .setView(b.root)
            .setPositiveButton(R.string.save, null)
            .setNegativeButton(R.string.cancel, null)
            .create()
        dialog.setOnShowListener {
            dialog.getButton(AlertDialog.BUTTON_POSITIVE).setOnClickListener {
                val pin = b.pinInput.text?.toString().orEmpty()
                val confirm = b.pinConfirmInput.text?.toString().orEmpty()
                b.pinLayout.error = null
                b.pinConfirmLayout.error = null
                when {
                    pin.length < MIN_LEN ->
                        b.pinLayout.error = activity.getString(R.string.pin_too_short, MIN_LEN)
                    pin != confirm ->
                        b.pinConfirmLayout.error = activity.getString(R.string.pin_mismatch)
                    else -> {
                        save(settings, pin)
                        dialog.dismiss()
                        onDone()
                    }
                }
            }
        }
        dialog.show()
    }

    private fun inflate(activity: Activity): DialogPinBinding {
        val b = DialogPinBinding.inflate(LayoutInflater.from(activity))
        val filter = arrayOf<InputFilter>(InputFilter.LengthFilter(MAX_LEN))
        b.pinInput.filters = filter
        b.pinConfirmInput.filters = filter
        return b
    }

    private fun save(settings: Settings, pin: String) {
        val saltBytes = ByteArray(16).also { SecureRandom().nextBytes(it) }
        val salt = saltBytes.toHex()
        settings.adminPinSalt = salt
        settings.adminPinHash = hash(salt, pin)
    }

    private fun verify(settings: Settings, pin: String): Boolean {
        val salt = settings.adminPinSalt ?: return false
        val expected = settings.adminPinHash ?: return false
        return MessageDigest.isEqual(hash(salt, pin).toByteArray(), expected.toByteArray())
    }

    private fun hash(salt: String, pin: String): String =
        MessageDigest.getInstance("SHA-256").digest("$salt:$pin".toByteArray()).toHex()

    private fun ByteArray.toHex() = joinToString("") { "%02x".format(it) }
}
