package com.saif.faceattendance.face

import android.content.Context
import android.graphics.Bitmap
import com.saif.faceattendance.data.Employee
import org.tensorflow.lite.Interpreter
import java.io.Closeable
import java.io.FileInputStream
import java.nio.ByteBuffer
import java.nio.ByteOrder
import java.nio.channels.FileChannel
import kotlin.math.sqrt

/**
 * Turns a cropped face image into a 192-number "face print" (embedding) using MobileFaceNet,
 * and compares face prints with cosine similarity (1.0 = identical, ~0 = unrelated).
 *
 * Not thread-safe: use one instance per thread.
 */
class FaceRecognizer(context: Context) : Closeable {

    private val interpreter: Interpreter
    private val input: ByteBuffer =
        ByteBuffer.allocateDirect(BATCH * SIZE * SIZE * 3 * 4).order(ByteOrder.nativeOrder())
    private val output = Array(BATCH) { FloatArray(EMBEDDING_SIZE) }
    private val pixels = IntArray(SIZE * SIZE)

    init {
        val model = context.assets.openFd(MODEL_FILE).use { fd ->
            FileInputStream(fd.fileDescriptor).channel.use { ch ->
                ch.map(FileChannel.MapMode.READ_ONLY, fd.startOffset, fd.declaredLength)
            }
        }
        interpreter = Interpreter(model, Interpreter.Options().setNumThreads(4))
    }

    /** Returns an L2-normalised embedding for [face] (a tight crop around the face). */
    fun embed(face: Bitmap): FloatArray {
        val scaled = if (face.width == SIZE && face.height == SIZE) face
        else Bitmap.createScaledBitmap(face, SIZE, SIZE, true)
        scaled.getPixels(pixels, 0, SIZE, 0, 0, SIZE, SIZE)

        // The model takes a fixed batch of 2 images; we feed the same face twice.
        input.rewind()
        repeat(BATCH) {
            for (p in pixels) {
                input.putFloat(((p shr 16 and 0xFF) - MEAN) / STD)
                input.putFloat(((p shr 8 and 0xFF) - MEAN) / STD)
                input.putFloat(((p and 0xFF) - MEAN) / STD)
            }
        }
        input.rewind()
        interpreter.run(input, output)
        return normalize(output[0].copyOf())
    }

    override fun close() = interpreter.close()

    data class Match(val employee: Employee, val similarity: Float)

    companion object {
        private const val MODEL_FILE = "MobileFaceNet.tflite"
        private const val BATCH = 2
        const val SIZE = 112
        const val EMBEDDING_SIZE = 192
        private const val MEAN = 127.5f
        private const val STD = 128f

        fun normalize(v: FloatArray): FloatArray {
            var sum = 0f
            for (x in v) sum += x * x
            val norm = sqrt(sum)
            if (norm > 0f) for (i in v.indices) v[i] /= norm
            return v
        }

        /** Cosine similarity of two L2-normalised vectors. */
        fun similarity(a: FloatArray, b: FloatArray): Float {
            var dot = 0f
            for (i in a.indices) dot += a[i] * b[i]
            return dot
        }

        /** Average of several embeddings of the same person (more robust enrollment). */
        fun average(embeddings: List<FloatArray>): FloatArray {
            val avg = FloatArray(embeddings.first().size)
            for (e in embeddings) for (i in avg.indices) avg[i] += e[i]
            return normalize(avg)
        }

        /** Best matching employee for [embedding], or null if there are no employees. */
        fun bestMatch(embedding: FloatArray, employees: List<Employee>): Match? =
            employees
                .filter { it.embedding.size == embedding.size }
                .map { Match(it, similarity(embedding, it.embedding)) }
                .maxByOrNull { it.similarity }
    }
}
