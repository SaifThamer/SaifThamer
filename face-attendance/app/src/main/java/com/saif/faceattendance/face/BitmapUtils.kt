package com.saif.faceattendance.face

import android.graphics.Bitmap
import android.graphics.Matrix
import android.graphics.Rect
import java.io.File
import java.io.FileOutputStream
import kotlin.math.max
import kotlin.math.min
import kotlin.math.roundToInt

object BitmapUtils {

    fun rotate(src: Bitmap, degrees: Int): Bitmap {
        if (degrees % 360 == 0) return src
        val m = Matrix().apply { postRotate(degrees.toFloat()) }
        return Bitmap.createBitmap(src, 0, 0, src.width, src.height, m, true)
    }

    /**
     * Crops a square region around [box], enlarged by [margin] (fraction of the box size)
     * and clamped to the bitmap.
     */
    fun cropFace(src: Bitmap, box: Rect, margin: Float = 0.0f): Bitmap? {
        val size = max(box.width(), box.height()) * (1f + margin)
        val cx = box.exactCenterX()
        val cy = box.exactCenterY()
        val left = max(0, (cx - size / 2).roundToInt())
        val top = max(0, (cy - size / 2).roundToInt())
        val right = min(src.width, (cx + size / 2).roundToInt())
        val bottom = min(src.height, (cy + size / 2).roundToInt())
        val w = right - left
        val h = bottom - top
        if (w < 20 || h < 20) return null
        return Bitmap.createBitmap(src, left, top, w, h)
    }

    fun saveJpeg(bitmap: Bitmap, file: File, quality: Int = 90) {
        file.parentFile?.mkdirs()
        FileOutputStream(file).use { bitmap.compress(Bitmap.CompressFormat.JPEG, quality, it) }
    }
}
