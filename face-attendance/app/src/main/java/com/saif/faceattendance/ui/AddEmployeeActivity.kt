package com.saif.faceattendance.ui

import android.graphics.BitmapFactory
import android.os.Bundle
import android.widget.Toast
import androidx.activity.result.contract.ActivityResultContracts
import androidx.appcompat.app.AppCompatActivity
import androidx.lifecycle.lifecycleScope
import com.saif.faceattendance.R
import com.saif.faceattendance.data.AppDatabase
import com.saif.faceattendance.data.Employee
import com.saif.faceattendance.databinding.ActivityAddEmployeeBinding
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import java.io.File

class AddEmployeeActivity : AppCompatActivity() {

    private lateinit var binding: ActivityAddEmployeeBinding
    private lateinit var db: AppDatabase
    private var embedding: FloatArray? = null
    private var photoPath: String? = null
    private var saved = false

    private val captureFace =
        registerForActivityResult(ActivityResultContracts.StartActivityForResult()) { result ->
            val data = result.data
            if (result.resultCode != RESULT_OK || data == null) return@registerForActivityResult
            val emb = data.getFloatArrayExtra(FaceCaptureActivity.EXTRA_EMBEDDING)
                ?: return@registerForActivityResult
            deleteUnsavedPhoto()
            embedding = emb
            photoPath = data.getStringExtra(FaceCaptureActivity.EXTRA_PHOTO_PATH)
            photoPath?.let { binding.facePhoto.setImageBitmap(BitmapFactory.decodeFile(it)) }
            binding.faceStatus.setText(R.string.face_captured)
            binding.faceStatus.setTextColor(getColor(R.color.success))
            binding.captureButton.setText(R.string.recapture_face)
        }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        binding = ActivityAddEmployeeBinding.inflate(layoutInflater)
        setContentView(binding.root)
        supportActionBar?.setDisplayHomeAsUpEnabled(true)
        db = AppDatabase.get(this)

        binding.captureButton.setOnClickListener {
            captureFace.launch(FaceCaptureActivity.enrollIntent(this))
        }
        binding.saveButton.setOnClickListener { save() }
    }

    override fun onSupportNavigateUp(): Boolean {
        finish()
        return true
    }

    override fun onDestroy() {
        super.onDestroy()
        if (isFinishing && !saved) deleteUnsavedPhoto()
    }

    private fun deleteUnsavedPhoto() {
        photoPath?.let { File(it).delete() }
        photoPath = null
    }

    private fun save() {
        val name = binding.nameInput.text?.toString()?.trim().orEmpty()
        val code = binding.codeInput.text?.toString()?.trim().orEmpty()
        val department = binding.departmentInput.text?.toString()?.trim().orEmpty()
        val phone = binding.phoneInput.text?.toString()?.trim().orEmpty()

        binding.nameLayout.error = null
        binding.codeLayout.error = null
        var valid = true
        if (name.isEmpty()) {
            binding.nameLayout.error = getString(R.string.error_required)
            valid = false
        }
        if (code.isEmpty()) {
            binding.codeLayout.error = getString(R.string.error_required)
            valid = false
        }
        val emb = embedding
        if (emb == null) {
            Toast.makeText(this, R.string.error_no_face, Toast.LENGTH_LONG).show()
            valid = false
        }
        if (!valid || emb == null) return

        binding.saveButton.isEnabled = false
        lifecycleScope.launch {
            val error = withContext(Dispatchers.IO) {
                if (db.codeExists(code)) return@withContext getString(R.string.error_code_exists)
                db.insertEmployee(
                    Employee(
                        name = name,
                        code = code,
                        department = department,
                        phone = phone,
                        photoPath = photoPath,
                        embedding = emb,
                    )
                )
                null
            }
            if (error != null) {
                binding.codeLayout.error = error
                binding.saveButton.isEnabled = true
                return@launch
            }
            saved = true
            Toast.makeText(this@AddEmployeeActivity, getString(R.string.employee_saved, name), Toast.LENGTH_LONG).show()
            finish()
        }
    }
}
