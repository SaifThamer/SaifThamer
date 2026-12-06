package com.saif.faceattendance.ui

import android.app.DatePickerDialog
import android.content.Intent
import android.os.Bundle
import android.view.LayoutInflater
import android.view.Menu
import android.view.MenuItem
import android.view.View
import android.view.ViewGroup
import android.widget.Toast
import androidx.appcompat.app.AppCompatActivity
import androidx.core.content.FileProvider
import androidx.lifecycle.lifecycleScope
import androidx.recyclerview.widget.LinearLayoutManager
import androidx.recyclerview.widget.RecyclerView
import com.saif.faceattendance.R
import com.saif.faceattendance.data.AppDatabase
import com.saif.faceattendance.data.AttendanceRecord
import com.saif.faceattendance.data.AttendanceType
import com.saif.faceattendance.data.TimeUtils
import com.saif.faceattendance.databinding.ActivityListBinding
import com.saif.faceattendance.databinding.ItemAttendanceBinding
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import java.io.File
import java.util.Calendar
import java.util.Locale

class AttendanceLogActivity : AppCompatActivity() {

    private lateinit var binding: ActivityListBinding
    private lateinit var db: AppDatabase
    private val adapter = AttendanceAdapter()
    private var day = System.currentTimeMillis()
    private var records: List<AttendanceRecord> = emptyList()

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        binding = ActivityListBinding.inflate(layoutInflater)
        setContentView(binding.root)
        supportActionBar?.setDisplayHomeAsUpEnabled(true)
        db = AppDatabase.get(this)

        binding.fab.visibility = View.GONE
        binding.recycler.layoutManager = LinearLayoutManager(this)
        binding.recycler.adapter = adapter
        binding.emptyText.setText(R.string.no_records)
        binding.dateButton.setOnClickListener { pickDate() }
        binding.prevDay.setOnClickListener { shiftDay(-1) }
        binding.nextDay.setOnClickListener { shiftDay(1) }
        load()
    }

    override fun onSupportNavigateUp(): Boolean {
        finish()
        return true
    }

    override fun onCreateOptionsMenu(menu: Menu): Boolean {
        menuInflater.inflate(R.menu.log, menu)
        return true
    }

    override fun onOptionsItemSelected(item: MenuItem): Boolean =
        if (item.itemId == R.id.action_export) {
            exportCsv()
            true
        } else super.onOptionsItemSelected(item)

    private fun shiftDay(delta: Int) {
        day = Calendar.getInstance().apply {
            timeInMillis = day
            add(Calendar.DAY_OF_MONTH, delta)
        }.timeInMillis
        load()
    }

    private fun pickDate() {
        val cal = Calendar.getInstance().apply { timeInMillis = day }
        DatePickerDialog(
            this,
            { _, y, m, d ->
                day = Calendar.getInstance().apply { set(y, m, d, 12, 0, 0) }.timeInMillis
                load()
            },
            cal.get(Calendar.YEAR), cal.get(Calendar.MONTH), cal.get(Calendar.DAY_OF_MONTH)
        ).show()
    }

    private fun load() {
        binding.dateButton.text = TimeUtils.formatDate(day)
        lifecycleScope.launch {
            val (start, end) = TimeUtils.dayRange(day)
            records = withContext(Dispatchers.IO) { db.getAttendance(start, end) }
            adapter.submit(records)
            binding.emptyText.visibility = if (records.isEmpty()) View.VISIBLE else View.GONE
            val ins = records.count { it.type == AttendanceType.IN }
            val outs = records.size - ins
            binding.summaryText.text = getString(R.string.log_summary, ins, outs)
        }
    }

    private fun exportCsv() {
        if (records.isEmpty()) {
            Toast.makeText(this, R.string.no_records, Toast.LENGTH_SHORT).show()
            return
        }
        val dir = File(cacheDir, "exports").apply { mkdirs() }
        val file = File(dir, "attendance_${TimeUtils.formatIso(day).substring(0, 10)}.csv")
        val csv = buildString {
            append('﻿') // BOM so Excel shows Arabic correctly
            append("الاسم,الرقم الوظيفي,النوع,الوقت,نسبة التطابق\n")
            for (r in records.sortedBy { it.timestamp }) {
                append(csvField(r.employeeName)).append(',')
                append(csvField(r.employeeCode)).append(',')
                append(if (r.type == AttendanceType.IN) "حضور" else "انصراف").append(',')
                append(TimeUtils.formatIso(r.timestamp)).append(',')
                append(String.format(Locale.US, "%.0f%%", r.similarity * 100)).append('\n')
            }
        }
        file.writeText(csv)
        val uri = FileProvider.getUriForFile(this, "$packageName.fileprovider", file)
        val share = Intent(Intent.ACTION_SEND)
            .setType("text/csv")
            .putExtra(Intent.EXTRA_STREAM, uri)
            .addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION)
        startActivity(Intent.createChooser(share, getString(R.string.export)))
    }

    private fun csvField(s: String) = "\"" + s.replace("\"", "\"\"") + "\""
}

class AttendanceAdapter : RecyclerView.Adapter<AttendanceAdapter.Holder>() {

    private var items: List<AttendanceRecord> = emptyList()

    fun submit(list: List<AttendanceRecord>) {
        items = list
        notifyDataSetChanged()
    }

    class Holder(val b: ItemAttendanceBinding) : RecyclerView.ViewHolder(b.root)

    override fun onCreateViewHolder(parent: ViewGroup, viewType: Int) =
        Holder(ItemAttendanceBinding.inflate(LayoutInflater.from(parent.context), parent, false))

    override fun getItemCount() = items.size

    override fun onBindViewHolder(holder: Holder, position: Int) {
        val r = items[position]
        val ctx = holder.itemView.context
        holder.b.name.text = r.employeeName
        holder.b.code.text = r.employeeCode
        holder.b.time.text = TimeUtils.formatTime(r.timestamp)
        val isIn = r.type == AttendanceType.IN
        holder.b.typeBadge.setText(if (isIn) R.string.type_in else R.string.type_out)
        holder.b.typeBadge.setBackgroundResource(if (isIn) R.drawable.badge_in else R.drawable.badge_out)
        holder.b.similarity.text = ctx.getString(R.string.match_percent, (r.similarity * 100).toInt())
    }
}
