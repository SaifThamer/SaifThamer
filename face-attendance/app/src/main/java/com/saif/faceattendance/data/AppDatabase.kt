package com.saif.faceattendance.data

import android.content.ContentValues
import android.content.Context
import android.database.sqlite.SQLiteDatabase
import android.database.sqlite.SQLiteOpenHelper
import java.io.File
import java.nio.ByteBuffer
import java.nio.ByteOrder

/** Local SQLite storage for employees (with their face embeddings) and attendance records. */
class AppDatabase private constructor(context: Context) :
    SQLiteOpenHelper(context.applicationContext, DB_NAME, null, DB_VERSION) {

    override fun onConfigure(db: SQLiteDatabase) {
        db.setForeignKeyConstraintsEnabled(true)
    }

    override fun onCreate(db: SQLiteDatabase) {
        db.execSQL(
            """
            CREATE TABLE employees (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                name TEXT NOT NULL,
                code TEXT NOT NULL UNIQUE,
                department TEXT NOT NULL DEFAULT '',
                phone TEXT NOT NULL DEFAULT '',
                photo_path TEXT,
                embedding BLOB NOT NULL,
                created_at INTEGER NOT NULL
            )
            """.trimIndent()
        )
        db.execSQL(
            """
            CREATE TABLE attendance (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                employee_id INTEGER NOT NULL REFERENCES employees(id) ON DELETE CASCADE,
                type TEXT NOT NULL,
                timestamp INTEGER NOT NULL,
                similarity REAL NOT NULL DEFAULT 0
            )
            """.trimIndent()
        )
        db.execSQL("CREATE INDEX idx_attendance_time ON attendance(timestamp)")
        db.execSQL("CREATE INDEX idx_attendance_emp ON attendance(employee_id, timestamp)")
    }

    override fun onUpgrade(db: SQLiteDatabase, oldVersion: Int, newVersion: Int) = Unit

    // ---------------------------------------------------------------- employees

    fun insertEmployee(e: Employee): Long {
        val values = ContentValues().apply {
            put("name", e.name)
            put("code", e.code)
            put("department", e.department)
            put("phone", e.phone)
            put("photo_path", e.photoPath)
            put("embedding", e.embedding.toBytes())
            put("created_at", e.createdAt)
        }
        return writableDatabase.insertOrThrow("employees", null, values)
    }

    fun codeExists(code: String): Boolean =
        readableDatabase.rawQuery("SELECT 1 FROM employees WHERE code = ? LIMIT 1", arrayOf(code))
            .use { it.moveToFirst() }

    fun getEmployees(): List<Employee> {
        val list = ArrayList<Employee>()
        readableDatabase.rawQuery(
            "SELECT id, name, code, department, phone, photo_path, embedding, created_at " +
                "FROM employees ORDER BY name COLLATE NOCASE",
            null
        ).use { c ->
            while (c.moveToNext()) {
                list += Employee(
                    id = c.getLong(0),
                    name = c.getString(1),
                    code = c.getString(2),
                    department = c.getString(3),
                    phone = c.getString(4),
                    photoPath = if (c.isNull(5)) null else c.getString(5),
                    embedding = c.getBlob(6).toFloats(),
                    createdAt = c.getLong(7),
                )
            }
        }
        return list
    }

    fun employeeCount(): Int =
        readableDatabase.rawQuery("SELECT COUNT(*) FROM employees", null)
            .use { if (it.moveToFirst()) it.getInt(0) else 0 }

    fun deleteEmployee(e: Employee) {
        writableDatabase.delete("employees", "id = ?", arrayOf(e.id.toString()))
        e.photoPath?.let { File(it).delete() }
    }

    // --------------------------------------------------------------- attendance

    fun addAttendance(employeeId: Long, type: AttendanceType, time: Long, similarity: Float): Long {
        val values = ContentValues().apply {
            put("employee_id", employeeId)
            put("type", type.name)
            put("timestamp", time)
            put("similarity", similarity)
        }
        return writableDatabase.insertOrThrow("attendance", null, values)
    }

    /** Last record of [employeeId] between [from] (inclusive) and [to] (exclusive), or null. */
    fun lastAttendance(employeeId: Long, from: Long, to: Long): AttendanceRecord? =
        query(
            "WHERE a.employee_id = ? AND a.timestamp >= ? AND a.timestamp < ? " +
                "ORDER BY a.timestamp DESC LIMIT 1",
            arrayOf(employeeId.toString(), from.toString(), to.toString())
        ).firstOrNull()

    fun getAttendance(from: Long, to: Long): List<AttendanceRecord> =
        query(
            "WHERE a.timestamp >= ? AND a.timestamp < ? ORDER BY a.timestamp DESC",
            arrayOf(from.toString(), to.toString())
        )

    /** Number of distinct employees with a check-in in the period. */
    fun presentCount(from: Long, to: Long): Int =
        readableDatabase.rawQuery(
            "SELECT COUNT(DISTINCT employee_id) FROM attendance " +
                "WHERE type = 'IN' AND timestamp >= ? AND timestamp < ?",
            arrayOf(from.toString(), to.toString())
        ).use { if (it.moveToFirst()) it.getInt(0) else 0 }

    private fun query(where: String, args: Array<String>): List<AttendanceRecord> {
        val list = ArrayList<AttendanceRecord>()
        readableDatabase.rawQuery(
            "SELECT a.id, a.employee_id, e.name, e.code, a.type, a.timestamp, a.similarity " +
                "FROM attendance a JOIN employees e ON e.id = a.employee_id $where",
            args
        ).use { c ->
            while (c.moveToNext()) {
                list += AttendanceRecord(
                    id = c.getLong(0),
                    employeeId = c.getLong(1),
                    employeeName = c.getString(2),
                    employeeCode = c.getString(3),
                    type = AttendanceType.valueOf(c.getString(4)),
                    timestamp = c.getLong(5),
                    similarity = c.getFloat(6),
                )
            }
        }
        return list
    }

    companion object {
        private const val DB_NAME = "attendance.db"
        private const val DB_VERSION = 1

        @Volatile
        private var instance: AppDatabase? = null

        fun get(context: Context): AppDatabase =
            instance ?: synchronized(this) {
                instance ?: AppDatabase(context).also { instance = it }
            }

        private fun FloatArray.toBytes(): ByteArray {
            val buf = ByteBuffer.allocate(size * 4).order(ByteOrder.LITTLE_ENDIAN)
            forEach { buf.putFloat(it) }
            return buf.array()
        }

        private fun ByteArray.toFloats(): FloatArray {
            val buf = ByteBuffer.wrap(this).order(ByteOrder.LITTLE_ENDIAN)
            return FloatArray(size / 4) { buf.getFloat() }
        }
    }
}
