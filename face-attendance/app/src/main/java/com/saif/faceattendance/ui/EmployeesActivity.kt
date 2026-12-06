package com.saif.faceattendance.ui

import android.content.Intent
import android.graphics.BitmapFactory
import android.os.Bundle
import android.view.LayoutInflater
import android.view.View
import android.view.ViewGroup
import androidx.appcompat.app.AlertDialog
import androidx.appcompat.app.AppCompatActivity
import androidx.lifecycle.lifecycleScope
import androidx.recyclerview.widget.LinearLayoutManager
import androidx.recyclerview.widget.RecyclerView
import com.saif.faceattendance.R
import com.saif.faceattendance.data.AppDatabase
import com.saif.faceattendance.data.Employee
import com.saif.faceattendance.databinding.ActivityListBinding
import com.saif.faceattendance.databinding.ItemEmployeeBinding
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

class EmployeesActivity : AppCompatActivity() {

    private lateinit var binding: ActivityListBinding
    private lateinit var db: AppDatabase
    private val adapter = EmployeeAdapter { confirmDelete(it) }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        binding = ActivityListBinding.inflate(layoutInflater)
        setContentView(binding.root)
        supportActionBar?.setDisplayHomeAsUpEnabled(true)
        db = AppDatabase.get(this)

        binding.headerBar.visibility = View.GONE
        binding.recycler.layoutManager = LinearLayoutManager(this)
        binding.recycler.adapter = adapter
        binding.emptyText.setText(R.string.no_employees_yet)
        binding.fab.setOnClickListener {
            startActivity(Intent(this, AddEmployeeActivity::class.java))
        }
    }

    override fun onResume() {
        super.onResume()
        load()
    }

    override fun onSupportNavigateUp(): Boolean {
        finish()
        return true
    }

    private fun load() {
        lifecycleScope.launch {
            val list = withContext(Dispatchers.IO) { db.getEmployees() }
            adapter.submit(list)
            binding.emptyText.visibility = if (list.isEmpty()) View.VISIBLE else View.GONE
            title = getString(R.string.employees_count, list.size)
        }
    }

    private fun confirmDelete(e: Employee) {
        AlertDialog.Builder(this)
            .setTitle(R.string.delete_employee)
            .setMessage(getString(R.string.delete_employee_confirm, e.name))
            .setPositiveButton(R.string.delete) { _, _ ->
                lifecycleScope.launch {
                    withContext(Dispatchers.IO) { db.deleteEmployee(e) }
                    load()
                }
            }
            .setNegativeButton(R.string.cancel, null)
            .show()
    }
}

class EmployeeAdapter(
    private val onDelete: (Employee) -> Unit,
) : RecyclerView.Adapter<EmployeeAdapter.Holder>() {

    private var items: List<Employee> = emptyList()

    fun submit(list: List<Employee>) {
        items = list
        notifyDataSetChanged()
    }

    class Holder(val b: ItemEmployeeBinding) : RecyclerView.ViewHolder(b.root)

    override fun onCreateViewHolder(parent: ViewGroup, viewType: Int) =
        Holder(ItemEmployeeBinding.inflate(LayoutInflater.from(parent.context), parent, false))

    override fun getItemCount() = items.size

    override fun onBindViewHolder(holder: Holder, position: Int) {
        val e = items[position]
        holder.b.name.text = e.name
        holder.b.details.text = listOf(e.code, e.department, e.phone)
            .filter { it.isNotBlank() }.joinToString(" • ")
        val bmp = e.photoPath?.let { BitmapFactory.decodeFile(it) }
        if (bmp != null) holder.b.photo.setImageBitmap(bmp)
        else holder.b.photo.setImageResource(R.drawable.ic_person)
        holder.b.deleteButton.setOnClickListener { onDelete(e) }
    }
}
