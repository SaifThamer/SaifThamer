package com.saif.faceattendance.data

import java.text.SimpleDateFormat
import java.util.Calendar
import java.util.Locale

object TimeUtils {
    private val locale = Locale("ar")

    /** [start, end) of the day that contains [time]. */
    fun dayRange(time: Long = System.currentTimeMillis()): Pair<Long, Long> {
        val cal = Calendar.getInstance().apply {
            timeInMillis = time
            set(Calendar.HOUR_OF_DAY, 0)
            set(Calendar.MINUTE, 0)
            set(Calendar.SECOND, 0)
            set(Calendar.MILLISECOND, 0)
        }
        val start = cal.timeInMillis
        cal.add(Calendar.DAY_OF_MONTH, 1)
        return start to cal.timeInMillis
    }

    fun formatTime(time: Long): String = SimpleDateFormat("hh:mm a", locale).format(time)

    fun formatDate(time: Long): String = SimpleDateFormat("EEEE d MMMM yyyy", locale).format(time)

    /** Machine-friendly format used in CSV exports. */
    fun formatIso(time: Long): String =
        SimpleDateFormat("yyyy-MM-dd HH:mm:ss", Locale.US).format(time)
}
