package com.saif.faceattendance.data

data class Employee(
    val id: Long = 0,
    val name: String,
    val code: String,
    val department: String,
    val phone: String,
    val photoPath: String?,
    val embedding: FloatArray,
    val createdAt: Long = System.currentTimeMillis(),
)

enum class AttendanceType { IN, OUT }

data class AttendanceRecord(
    val id: Long,
    val employeeId: Long,
    val employeeName: String,
    val employeeCode: String,
    val type: AttendanceType,
    val timestamp: Long,
    val similarity: Float,
)
