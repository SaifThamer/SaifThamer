package com.saif.faceattendance.ui

import android.content.Intent
import android.os.Bundle
import android.view.LayoutInflater
import android.view.Menu
import android.view.MenuItem
import android.widget.Toast
import androidx.appcompat.app.AlertDialog
import androidx.appcompat.app.AppCompatActivity
import androidx.lifecycle.lifecycleScope
import com.saif.faceattendance.R
import com.saif.faceattendance.data.AppDatabase
import com.saif.faceattendance.data.AttendanceType
import com.saif.faceattendance.data.Settings
import com.saif.faceattendance.data.TimeUtils
import com.saif.faceattendance.databinding.ActivityMainBinding
import com.saif.faceattendance.databinding.DialogSettingsBinding
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.delay
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import kotlin.math.roundToInt

class MainActivity : AppCompatActivity() {

    private lateinit var binding: ActivityMainBinding
    private lateinit var db: AppDatabase
    private var clockJob: Job? = null
    private var employeeCount = 0

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        binding = ActivityMainBinding.inflate(layoutInflater)
        setContentView(binding.root)
        db = AppDatabase.get(this)

        binding.checkInButton.setOnClickListener { startAttendance(AttendanceType.IN) }
        binding.checkOutButton.setOnClickListener { startAttendance(AttendanceType.OUT) }
        binding.addEmployeeButton.setOnClickListener {
            AdminAuth.requireAdmin(this) {
                startActivity(Intent(this, AddEmployeeActivity::class.java))
            }
        }
        binding.employeesButton.setOnClickListener {
            AdminAuth.requireAdmin(this) {
                startActivity(Intent(this, EmployeesActivity::class.java))
            }
        }
        binding.logButton.setOnClickListener {
            AdminAuth.requireAdmin(this) {
                startActivity(Intent(this, AttendanceLogActivity::class.java))
            }
        }
    }

    override fun onResume() {
        super.onResume()
        // Back on the shared home screen: management screens need the PIN again.
        AdminAuth.lock()
        refreshStats()
        clockJob = lifecycleScope.launch {
            while (isActive) {
                val now = System.currentTimeMillis()
                binding.timeText.text = TimeUtils.formatTime(now)
                binding.dateText.text = TimeUtils.formatDate(now)
                delay(1000)
            }
        }
    }

    override fun onPause() {
        super.onPause()
        clockJob?.cancel()
    }

    private fun refreshStats() {
        lifecycleScope.launch {
            val (start, end) = TimeUtils.dayRange()
            val (employees, present) = withContext(Dispatchers.IO) {
                db.employeeCount() to db.presentCount(start, end)
            }
            employeeCount = employees
            binding.statEmployees.text = employees.toString()
            binding.statPresent.text = present.toString()
            binding.statAbsent.text = (employees - present).coerceAtLeast(0).toString()
        }
    }

    private fun startAttendance(type: AttendanceType) {
        if (employeeCount == 0) {
            Toast.makeText(this, R.string.no_employees_yet, Toast.LENGTH_LONG).show()
            return
        }
        startActivity(FaceCaptureActivity.attendIntent(this, type))
    }

    override fun onCreateOptionsMenu(menu: Menu): Boolean {
        menuInflater.inflate(R.menu.main, menu)
        return true
    }

    override fun onOptionsItemSelected(item: MenuItem): Boolean =
        if (item.itemId == R.id.action_settings) {
            AdminAuth.requireAdmin(this) { showSettings() }
            true
        } else super.onOptionsItemSelected(item)

    private fun showSettings() {
        val settings = Settings(this)
        val view = DialogSettingsBinding.inflate(LayoutInflater.from(this))
        view.thresholdSlider.value = (settings.matchThreshold * 100).roundToInt().toFloat()
            .coerceIn(view.thresholdSlider.valueFrom, view.thresholdSlider.valueTo)
        view.blinkSwitch.isChecked = settings.requireBlink
        val dialog = AlertDialog.Builder(this)
            .setTitle(R.string.settings)
            .setView(view.root)
            .setPositiveButton(R.string.save) { _, _ ->
                settings.matchThreshold = view.thresholdSlider.value / 100f
                settings.requireBlink = view.blinkSwitch.isChecked
            }
            .setNeutralButton(R.string.reset_defaults) { _, _ ->
                settings.matchThreshold = Settings.DEFAULT_THRESHOLD
                settings.requireBlink = true
            }
            .setNegativeButton(R.string.cancel, null)
            .show()
        // Settings is opened from the home screen, so lock again once it is closed.
        dialog.setOnDismissListener { AdminAuth.lock() }
        view.changePinButton.setOnClickListener {
            AdminAuth.changePin(this) // still unlocked here: goes straight to the new PIN
            dialog.dismiss()
        }
    }
}
