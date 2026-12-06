package com.saif.faceattendance.ui

import android.content.Context
import android.graphics.Canvas
import android.graphics.Color
import android.graphics.Paint
import android.graphics.Path
import android.graphics.RectF
import android.util.AttributeSet
import android.view.View

/** Dims the camera preview except for an oval guide where the face should be placed. */
class FaceOverlayView @JvmOverloads constructor(
    context: Context,
    attrs: AttributeSet? = null,
) : View(context, attrs) {

    private val dimPaint = Paint().apply { color = Color.argb(150, 0, 0, 0) }
    private val borderPaint = Paint(Paint.ANTI_ALIAS_FLAG).apply {
        style = Paint.Style.STROKE
        strokeWidth = 8f
        color = Color.WHITE
    }
    private val oval = RectF()
    private val path = Path()

    var borderColor: Int
        get() = borderPaint.color
        set(value) {
            borderPaint.color = value
            invalidate()
        }

    override fun onDraw(canvas: Canvas) {
        super.onDraw(canvas)
        val w = width.toFloat()
        val h = height.toFloat()
        val ow = w * 0.72f
        val oh = ow * 1.3f
        val cx = w / 2
        val cy = h * 0.42f
        oval.set(cx - ow / 2, cy - oh / 2, cx + ow / 2, cy + oh / 2)

        path.reset()
        path.fillType = Path.FillType.EVEN_ODD
        path.addRect(0f, 0f, w, h, Path.Direction.CW)
        path.addOval(oval, Path.Direction.CW)
        canvas.drawPath(path, dimPaint)
        canvas.drawOval(oval, borderPaint)
    }
}
