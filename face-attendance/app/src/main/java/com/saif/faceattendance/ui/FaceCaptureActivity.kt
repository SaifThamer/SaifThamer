package com.saif.faceattendance.ui

import android.Manifest
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.graphics.Color
import android.media.AudioManager
import android.media.ToneGenerator
import android.os.Bundle
import android.util.Log
import android.util.Size
import android.view.View
import android.view.WindowManager
import androidx.activity.result.contract.ActivityResultContracts
import androidx.appcompat.app.AlertDialog
import androidx.appcompat.app.AppCompatActivity
import androidx.camera.core.CameraSelector
import androidx.camera.core.ImageAnalysis
import androidx.camera.core.ImageProxy
import androidx.camera.core.Preview
import androidx.camera.core.resolutionselector.ResolutionSelector
import androidx.camera.core.resolutionselector.ResolutionStrategy
import androidx.camera.lifecycle.ProcessCameraProvider
import androidx.core.content.ContextCompat
import com.google.android.gms.tasks.Tasks
import com.google.mlkit.vision.common.InputImage
import com.google.mlkit.vision.face.Face
import com.google.mlkit.vision.face.FaceDetection
import com.google.mlkit.vision.face.FaceDetector
import com.google.mlkit.vision.face.FaceDetectorOptions
import com.saif.faceattendance.R
import com.saif.faceattendance.data.AppDatabase
import com.saif.faceattendance.data.AttendanceType
import com.saif.faceattendance.data.Employee
import com.saif.faceattendance.data.Settings
import com.saif.faceattendance.data.TimeUtils
import com.saif.faceattendance.databinding.ActivityFaceCaptureBinding
import com.saif.faceattendance.face.BitmapUtils
import com.saif.faceattendance.face.FaceRecognizer
import java.io.File
import java.util.concurrent.ExecutorService
import java.util.concurrent.Executors
import kotlin.math.abs

/**
 * Camera screen used for two things:
 *  - ENROLL: capture several samples of a new employee's face and return the averaged face print.
 *  - ATTEND: recognise the face in front of the camera and record check-in / check-out.
 */
class FaceCaptureActivity : AppCompatActivity() {

    enum class Mode { ENROLL, ATTEND }

    private lateinit var binding: ActivityFaceCaptureBinding
    private lateinit var detector: FaceDetector
    private lateinit var db: AppDatabase
    private lateinit var mode: Mode
    private var attendanceType = AttendanceType.IN
    private var lensFacing = CameraSelector.LENS_FACING_FRONT

    private val analysisExecutor: ExecutorService = Executors.newSingleThreadExecutor()

    @Volatile
    private var finished = false
    private var lastStatus = 0

    // --- State below is only touched on the analysis thread ---
    private var recognizer: FaceRecognizer? = null
    private var employees: List<Employee> = emptyList()
    private var threshold = Settings.DEFAULT_THRESHOLD
    private var requireBlink = true
    private var trackingId: Int? = null
    private var eyesClosedSeen = false
    private var candidateId = -1L
    private var candidateHits = 0
    private var unknownFrames = 0
    private val enrollSamples = ArrayList<FloatArray>()
    private var enrollPhoto: Bitmap? = null
    private var lastSampleAt = 0L

    private val permissionLauncher =
        registerForActivityResult(ActivityResultContracts.RequestPermission()) { granted ->
            if (granted) startCamera() else {
                AlertDialog.Builder(this)
                    .setMessage(R.string.camera_permission_needed)
                    .setPositiveButton(android.R.string.ok) { _, _ -> finish() }
                    .setCancelable(false)
                    .show()
            }
        }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        binding = ActivityFaceCaptureBinding.inflate(layoutInflater)
        setContentView(binding.root)
        window.addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)

        mode = Mode.valueOf(intent.getStringExtra(EXTRA_MODE) ?: Mode.ATTEND.name)
        attendanceType = AttendanceType.valueOf(
            intent.getStringExtra(EXTRA_TYPE) ?: AttendanceType.IN.name
        )
        db = AppDatabase.get(this)
        val settings = Settings(this)
        threshold = settings.matchThreshold
        requireBlink = settings.requireBlink

        binding.titleText.setText(
            when {
                mode == Mode.ENROLL -> R.string.title_enroll
                attendanceType == AttendanceType.IN -> R.string.check_in
                else -> R.string.check_out
            }
        )
        binding.progress.visibility = if (mode == Mode.ENROLL) View.VISIBLE else View.GONE
        binding.progress.max = ENROLL_SAMPLES
        binding.closeButton.setOnClickListener { finish() }
        binding.switchCameraButton.setOnClickListener {
            lensFacing = if (lensFacing == CameraSelector.LENS_FACING_FRONT)
                CameraSelector.LENS_FACING_BACK else CameraSelector.LENS_FACING_FRONT
            analysisExecutor.execute { resetTracking() }
            startCamera()
        }
        binding.resultDoneButton.setOnClickListener { finish() }

        detector = FaceDetection.getClient(
            FaceDetectorOptions.Builder()
                .setPerformanceMode(FaceDetectorOptions.PERFORMANCE_MODE_FAST)
                .setClassificationMode(FaceDetectorOptions.CLASSIFICATION_MODE_ALL)
                .setMinFaceSize(0.2f)
                .enableTracking()
                .build()
        )

        val appContext: Context = applicationContext
        analysisExecutor.execute {
            try {
                recognizer = FaceRecognizer(appContext)
                employees = db.getEmployees()
            } catch (e: Exception) {
                Log.e(TAG, "Failed to load face model", e)
                runOnUiThread {
                    AlertDialog.Builder(this)
                        .setMessage(getString(R.string.model_load_failed, e.message))
                        .setPositiveButton(android.R.string.ok) { _, _ -> finish() }
                        .setCancelable(false)
                        .show()
                }
            }
        }

        setStatus(R.string.status_starting)
        if (ContextCompat.checkSelfPermission(this, Manifest.permission.CAMERA)
            == PackageManager.PERMISSION_GRANTED
        ) startCamera() else permissionLauncher.launch(Manifest.permission.CAMERA)
    }

    override fun onDestroy() {
        super.onDestroy()
        finished = true
        detector.close()
        analysisExecutor.execute { recognizer?.close(); recognizer = null }
        analysisExecutor.shutdown()
    }

    // ------------------------------------------------------------------ camera

    private fun startCamera() {
        val future = ProcessCameraProvider.getInstance(this)
        future.addListener({
            val provider = try {
                future.get()
            } catch (e: Exception) {
                Log.e(TAG, "Camera provider unavailable", e)
                return@addListener
            }
            val preview = Preview.Builder().build().also {
                it.setSurfaceProvider(binding.previewView.surfaceProvider)
            }
            val analysis = ImageAnalysis.Builder()
                .setResolutionSelector(
                    ResolutionSelector.Builder()
                        .setResolutionStrategy(
                            ResolutionStrategy(
                                Size(640, 480),
                                ResolutionStrategy.FALLBACK_RULE_CLOSEST_HIGHER_THEN_LOWER
                            )
                        )
                        .build()
                )
                .setBackpressureStrategy(ImageAnalysis.STRATEGY_KEEP_ONLY_LATEST)
                .setOutputImageFormat(ImageAnalysis.OUTPUT_IMAGE_FORMAT_RGBA_8888)
                .build()
            analysis.setAnalyzer(analysisExecutor, ::analyze)

            var selector = CameraSelector.Builder().requireLensFacing(lensFacing).build()
            if (!hasCamera(provider, selector)) {
                lensFacing = if (lensFacing == CameraSelector.LENS_FACING_FRONT)
                    CameraSelector.LENS_FACING_BACK else CameraSelector.LENS_FACING_FRONT
                selector = CameraSelector.Builder().requireLensFacing(lensFacing).build()
            }
            try {
                provider.unbindAll()
                provider.bindToLifecycle(this, selector, preview, analysis)
            } catch (e: Exception) {
                Log.e(TAG, "Camera bind failed", e)
                setStatus(R.string.camera_error)
            }
        }, ContextCompat.getMainExecutor(this))
    }

    private fun hasCamera(provider: ProcessCameraProvider, selector: CameraSelector) =
        try {
            provider.hasCamera(selector)
        } catch (e: Exception) {
            false
        }

    // ---------------------------------------------------------------- analysis

    private fun analyze(proxy: ImageProxy) {
        val rec = recognizer
        if (finished || rec == null) {
            proxy.close()
            return
        }
        val bitmap = try {
            BitmapUtils.rotate(proxy.toBitmap(), proxy.imageInfo.rotationDegrees)
        } catch (e: Exception) {
            Log.w(TAG, "Frame conversion failed", e)
            return
        } finally {
            proxy.close()
        }

        val faces = try {
            Tasks.await(detector.process(InputImage.fromBitmap(bitmap, 0)))
        } catch (e: Exception) {
            Log.w(TAG, "Face detection failed", e)
            return
        }
        if (finished) return

        try {
            val face = checkFace(bitmap, faces) ?: return
            when (mode) {
                Mode.ENROLL -> handleEnroll(rec, bitmap, face)
                Mode.ATTEND -> handleAttend(rec, bitmap, face)
            }
        } catch (e: Exception) {
            Log.e(TAG, "Face processing failed", e)
        }
    }

    /** Returns the single, well-positioned face in the frame or null (and shows a hint). */
    private fun checkFace(bitmap: Bitmap, faces: List<Face>): Face? {
        if (faces.isEmpty()) {
            resetTracking()
            setStatus(R.string.status_no_face)
            return null
        }
        if (faces.size > 1) {
            resetTracking()
            setStatus(R.string.status_multiple_faces)
            return null
        }
        val face = faces[0]
        if (face.trackingId != trackingId) {
            resetTracking()
            trackingId = face.trackingId
        }
        if (face.boundingBox.width() < bitmap.width * MIN_FACE_RATIO) {
            setStatus(R.string.status_move_closer)
            return null
        }
        if (abs(face.headEulerAngleY) > MAX_ANGLE || abs(face.headEulerAngleZ) > MAX_ANGLE ||
            abs(face.headEulerAngleX) > MAX_ANGLE + 5
        ) {
            setStatus(R.string.status_look_straight)
            return null
        }
        return face
    }

    private fun eyesClosed(face: Face): Boolean {
        val l = face.leftEyeOpenProbability ?: return false
        val r = face.rightEyeOpenProbability ?: return false
        return l < EYE_CLOSED && r < EYE_CLOSED
    }

    private fun resetTracking() {
        trackingId = null
        eyesClosedSeen = false
        candidateId = -1L
        candidateHits = 0
        unknownFrames = 0
        if (enrollSamples.isNotEmpty()) {
            enrollSamples.clear()
            enrollPhoto = null
            runOnUiThread { binding.progress.progress = 0 }
        }
    }

    // ------------------------------------------------------------------ enroll

    private fun handleEnroll(rec: FaceRecognizer, bitmap: Bitmap, face: Face) {
        if (eyesClosed(face)) return
        val now = System.currentTimeMillis()
        if (now - lastSampleAt < SAMPLE_INTERVAL_MS) return
        val crop = BitmapUtils.cropFace(bitmap, face.boundingBox) ?: return
        val embedding = rec.embed(crop)
        lastSampleAt = now

        if (enrollSamples.isEmpty()) {
            // Refuse to register a face that already belongs to another employee.
            val existing = FaceRecognizer.bestMatch(embedding, employees)
            if (existing != null && existing.similarity >= threshold) {
                finished = true
                runOnUiThread {
                    AlertDialog.Builder(this)
                        .setMessage(getString(R.string.face_already_registered, existing.employee.name))
                        .setPositiveButton(android.R.string.ok) { _, _ -> finish() }
                        .setCancelable(false)
                        .show()
                }
                return
            }
            enrollPhoto = BitmapUtils.cropFace(bitmap, face.boundingBox, margin = 0.5f)
        }
        enrollSamples += embedding
        val count = enrollSamples.size
        runOnUiThread {
            binding.progress.progress = count
            binding.statusText.text = getString(R.string.status_capturing, count, ENROLL_SAMPLES)
        }
        lastStatus = 0
        if (count < ENROLL_SAMPLES) return

        val average = FaceRecognizer.average(enrollSamples)
        val consistent = enrollSamples.all { FaceRecognizer.similarity(it, average) >= 0.6f }
        if (!consistent) {
            enrollSamples.clear()
            enrollPhoto = null
            runOnUiThread { binding.progress.progress = 0 }
            setStatus(R.string.status_hold_still)
            return
        }

        finished = true
        val photo = enrollPhoto ?: crop
        val file = File(File(filesDir, "faces"), "face_$now.jpg")
        BitmapUtils.saveJpeg(photo, file)
        beep(success = true)
        runOnUiThread {
            setResult(
                RESULT_OK,
                Intent()
                    .putExtra(EXTRA_EMBEDDING, average)
                    .putExtra(EXTRA_PHOTO_PATH, file.absolutePath)
            )
            finish()
        }
    }

    // ------------------------------------------------------------------ attend

    private fun handleAttend(rec: FaceRecognizer, bitmap: Bitmap, face: Face) {
        if (eyesClosed(face)) {
            eyesClosedSeen = true
            return
        }
        val crop = BitmapUtils.cropFace(bitmap, face.boundingBox) ?: return
        val embedding = rec.embed(crop)
        val match = FaceRecognizer.bestMatch(embedding, employees)

        if (match == null || match.similarity < threshold) {
            candidateId = -1L
            candidateHits = 0
            unknownFrames++
            setStatus(if (unknownFrames >= UNKNOWN_FRAMES) R.string.status_unknown else R.string.status_recognizing)
            return
        }
        unknownFrames = 0
        if (match.employee.id == candidateId) candidateHits++ else {
            candidateId = match.employee.id
            candidateHits = 1
        }
        if (candidateHits < CONFIRM_FRAMES) {
            setStatus(R.string.status_recognizing)
            return
        }
        if (requireBlink && !eyesClosedSeen) {
            setStatus(R.string.status_blink)
            return
        }
        finished = true
        recordAttendance(match)
    }

    private fun recordAttendance(match: FaceRecognizer.Match) {
        val emp = match.employee
        val now = System.currentTimeMillis()
        val (dayStart, dayEnd) = TimeUtils.dayRange(now)
        val last = db.lastAttendance(emp.id, dayStart, dayEnd)

        val error: String? = when (attendanceType) {
            AttendanceType.IN ->
                if (last?.type == AttendanceType.IN)
                    getString(R.string.already_checked_in, TimeUtils.formatTime(last.timestamp))
                else null
            AttendanceType.OUT -> when {
                last == null -> getString(R.string.not_checked_in)
                last.type == AttendanceType.OUT ->
                    getString(R.string.already_checked_out, TimeUtils.formatTime(last.timestamp))
                else -> null
            }
        }
        if (error == null) db.addAttendance(emp.id, attendanceType, now, match.similarity)

        val message = error ?: getString(
            if (attendanceType == AttendanceType.IN) R.string.checked_in_at else R.string.checked_out_at,
            TimeUtils.formatTime(now)
        )
        val photo = emp.photoPath?.let { BitmapFactory.decodeFile(it) }
        beep(success = error == null)
        runOnUiThread { showResult(emp, photo, message, success = error == null) }
    }

    private fun showResult(emp: Employee, photo: Bitmap?, message: String, success: Boolean) {
        val color = ContextCompat.getColor(this, if (success) R.color.success else R.color.danger)
        binding.overlay.borderColor = color
        binding.statusText.visibility = View.GONE
        binding.switchCameraButton.visibility = View.GONE
        binding.resultCard.visibility = View.VISIBLE
        binding.resultIcon.setImageResource(if (success) R.drawable.ic_check_circle else R.drawable.ic_error)
        binding.resultIcon.setColorFilter(color)
        if (photo != null) binding.resultPhoto.setImageBitmap(photo)
        binding.resultName.text = emp.name
        binding.resultInfo.text = listOf(emp.code, emp.department).filter { it.isNotBlank() }
            .joinToString(" • ")
        binding.resultMessage.text = message
        binding.resultMessage.setTextColor(color)
        if (success) binding.root.postDelayed({ if (!isFinishing) finish() }, AUTO_CLOSE_MS)
    }

    // ------------------------------------------------------------------ helpers

    private fun setStatus(resId: Int) {
        if (resId == lastStatus) return
        lastStatus = resId
        runOnUiThread {
            binding.statusText.setText(resId)
            binding.overlay.borderColor = if (resId == R.string.status_unknown)
                ContextCompat.getColor(this, R.color.danger) else Color.WHITE
        }
    }

    private fun beep(success: Boolean) {
        try {
            val tone = ToneGenerator(AudioManager.STREAM_NOTIFICATION, 80)
            tone.startTone(
                if (success) ToneGenerator.TONE_PROP_ACK else ToneGenerator.TONE_PROP_NACK,
                250
            )
            binding.root.postDelayed({ tone.release() }, 400)
        } catch (_: Exception) {
            // Sound is optional.
        }
    }

    companion object {
        private const val TAG = "FaceCapture"
        const val EXTRA_MODE = "mode"
        const val EXTRA_TYPE = "type"
        const val EXTRA_EMBEDDING = "embedding"
        const val EXTRA_PHOTO_PATH = "photo_path"

        private const val ENROLL_SAMPLES = 5
        private const val SAMPLE_INTERVAL_MS = 350L
        private const val CONFIRM_FRAMES = 3
        private const val UNKNOWN_FRAMES = 8
        private const val MIN_FACE_RATIO = 0.25f
        private const val MAX_ANGLE = 15f
        private const val EYE_CLOSED = 0.3f
        private const val AUTO_CLOSE_MS = 3500L

        fun enrollIntent(context: Context) =
            Intent(context, FaceCaptureActivity::class.java)
                .putExtra(EXTRA_MODE, Mode.ENROLL.name)

        fun attendIntent(context: Context, type: AttendanceType) =
            Intent(context, FaceCaptureActivity::class.java)
                .putExtra(EXTRA_MODE, Mode.ATTEND.name)
                .putExtra(EXTRA_TYPE, type.name)
    }
}
