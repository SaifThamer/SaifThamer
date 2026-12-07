// حضور بالوجه — face-recognition attendance in the browser.
// Face detection, landmarks and 128-number face prints come from face-api.js (bundled in lib/).
// Everything is stored locally in this browser (localStorage).
{
'use strict';
const $ = s => document.querySelector(s);
const esc = s => String(s ?? '').replace(/[&<>"']/g, c => ({'&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;',"'":'&#39;'}[c]));
const sleep = ms => new Promise(r => setTimeout(r, ms));

// ------------------------------------------------------------------ storage
const store = {
  load(k, d) { try { const v = localStorage.getItem('fa_' + k); return v ? JSON.parse(v) : d; } catch { return d; } },
  save(k, v) {
    try { localStorage.setItem('fa_' + k, JSON.stringify(v)); return true; }
    catch { toast('تعذر الحفظ: مساحة التخزين في المتصفح ممتلئة'); return false; }
  },
};
let employees = store.load('employees', []);   // {id,name,code,dept,phone,photo,desc:number[128],created}
let records = store.load('records', []);       // {id,empId,type:'IN'|'OUT',ts,sim}
const settings = Object.assign({
  threshold: 55, blink: true, pinHash: null, pinSalt: null,
  // Official working hours. Days: 0 = Sunday … 6 = Saturday (default Sunday–Thursday).
  workStart: '08:00', workEnd: '16:00', grace: 10, workDays: [0, 1, 2, 3, 4],
}, store.load('settings', {}));
const saveEmployees = () => store.save('employees', employees);
const saveRecords = () => store.save('records', records);
const saveSettings = () => store.save('settings', settings);
const newId = () => Date.now().toString(36) + Math.random().toString(36).slice(2, 7);

// -------------------------------------------------------------------- time
const fmtTime = new Intl.DateTimeFormat('ar', { hour: '2-digit', minute: '2-digit' });
const fmtClock = new Intl.DateTimeFormat('ar', { hour: '2-digit', minute: '2-digit', second: '2-digit' });
const fmtDate = new Intl.DateTimeFormat('ar', { weekday: 'long', day: 'numeric', month: 'long', year: 'numeric' });
const pad = n => String(n).padStart(2, '0');
function dayRange(ts = Date.now()) {
  const d = new Date(ts); d.setHours(0, 0, 0, 0);
  const s = d.getTime(); d.setDate(d.getDate() + 1);
  return [s, d.getTime()];
}
const isoLocal = ts => { const d = new Date(ts); return `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())} ${pad(d.getHours())}:${pad(d.getMinutes())}:${pad(d.getSeconds())}`; };
const dateKey = ts => isoLocal(ts).slice(0, 10);
const DAY_NAMES = ['الأحد', 'الاثنين', 'الثلاثاء', 'الأربعاء', 'الخميس', 'الجمعة', 'السبت'];
// Clock time "HH:MM" on the same day as ts.
function atTime(ts, hhmm) {
  const [h, m] = hhmm.split(':').map(Number);
  const d = new Date(ts); d.setHours(h, m, 0, 0);
  return d.getTime();
}
const isWorkDay = ts => settings.workDays.includes(new Date(ts).getDay());
function fmtMin(min) {
  const h = Math.floor(min / 60), m = min % 60;
  const mm = m === 1 ? 'دقيقة واحدة' : m === 2 ? 'دقيقتان' : m <= 10 ? `${m} دقائق` : `${m} دقيقة`;
  const hh = h === 1 ? 'ساعة' : h === 2 ? 'ساعتان' : h <= 10 ? `${h} ساعات` : `${h} ساعة`;
  return h && m ? `${hh} و${mm}` : h ? hh : mm;
}
const fmtHHMM = hhmm => fmtTime.format(atTime(Date.now(), hhmm));
/** Lateness (check-in) or early leave (check-out) in minutes, by the official hours. */
function punctuality(type, ts, firstInToday) {
  if (!isWorkDay(ts)) return { offDay: true };
  if (type === 'IN') {
    if (!firstInToday) return {};
    const late = Math.floor((ts - atTime(ts, settings.workStart)) / 60000);
    return late > settings.grace ? { late } : {};
  }
  const early = Math.ceil((atTime(ts, settings.workEnd) - ts) / 60000);
  return early > 0 ? { early } : {};
}

// ------------------------------------------------------------------- toast
let toastTimer;
function toast(msg) {
  const t = $('#toast'); t.textContent = msg; t.hidden = false;
  clearTimeout(toastTimer); toastTimer = setTimeout(() => { t.hidden = true; }, 3500);
}

// ------------------------------------------------------------------- modal
function modal(html) {
  const scrim = document.createElement('div');
  scrim.className = 'scrim';
  scrim.innerHTML = `<div class="dlg" role="dialog" aria-modal="true">${html}</div>`;
  document.body.appendChild(scrim);
  const close = () => scrim.remove();
  scrim.addEventListener('click', e => { if (e.target === scrim) close(); });
  scrim.addEventListener('keydown', e => { if (e.key === 'Escape') close(); });
  setTimeout(() => scrim.querySelector('input,button')?.focus(), 0);
  return { el: scrim, close, q: s => scrim.querySelector(s) };
}
function confirmBox(title, msg, okText, onOk) {
  const m = modal(`<h3>${esc(title)}</h3><p>${esc(msg)}</p><div class="acts"><button class="btn danger" data-ok>${esc(okText)}</button><button class="btn" data-no>إلغاء</button></div>`);
  m.q('[data-ok]').onclick = () => { m.close(); onOk(); };
  m.q('[data-no]').onclick = m.close;
}

// ---------------------------------------------------------- admin PIN (sha256)
function sha256(str) {
  const K = [], H = [];
  const isPrime = n => { for (let f = 2; f * f <= n; f++) if (n % f === 0) return false; return true; };
  for (let n = 2, c = 0; c < 64; n++) if (isPrime(n)) {
    if (c < 8) H[c] = (Math.pow(n, 1 / 2) * 2 ** 32) | 0;
    K[c++] = (Math.pow(n, 1 / 3) * 2 ** 32) | 0;
  }
  const bytes = Array.from(new TextEncoder().encode(str));
  const bitLen = bytes.length * 8;
  bytes.push(0x80);
  while (bytes.length % 64 !== 56) bytes.push(0);
  for (let i = 7; i >= 0; i--) bytes.push(i >= 4 ? 0 : (bitLen >>> (i * 8)) & 0xff);
  const rot = (x, n) => (x >>> n) | (x << (32 - n));
  for (let o = 0; o < bytes.length; o += 64) {
    const w = [];
    for (let i = 0; i < 16; i++) w[i] = (bytes[o + i * 4] << 24) | (bytes[o + i * 4 + 1] << 16) | (bytes[o + i * 4 + 2] << 8) | bytes[o + i * 4 + 3];
    for (let i = 16; i < 64; i++) {
      const s0 = rot(w[i - 15], 7) ^ rot(w[i - 15], 18) ^ (w[i - 15] >>> 3);
      const s1 = rot(w[i - 2], 17) ^ rot(w[i - 2], 19) ^ (w[i - 2] >>> 10);
      w[i] = (w[i - 16] + s0 + w[i - 7] + s1) | 0;
    }
    let [a, b, c, d, e, f, g, h] = H;
    for (let i = 0; i < 64; i++) {
      const t1 = (h + (rot(e, 6) ^ rot(e, 11) ^ rot(e, 25)) + ((e & f) ^ (~e & g)) + K[i] + w[i]) | 0;
      const t2 = ((rot(a, 2) ^ rot(a, 13) ^ rot(a, 22)) + ((a & b) ^ (a & c) ^ (b & c))) | 0;
      h = g; g = f; f = e; e = (d + t1) | 0; d = c; c = b; b = a; a = (t1 + t2) | 0;
    }
    [a, b, c, d, e, f, g, h].forEach((v, i) => { H[i] = (H[i] + v) | 0; });
  }
  return H.map(v => (v >>> 0).toString(16).padStart(8, '0')).join('');
}
const admin = { unlocked: false, fails: 0, lockedUntil: 0 };
function requireAdmin(fn) {
  if (admin.unlocked) return fn();
  if (!settings.pinHash) return createPin('إنشاء رمز المدير (PIN)', () => { admin.unlocked = true; fn(); });
  askPin(fn);
}
function askPin(fn) {
  const left = admin.lockedUntil - Date.now();
  if (left > 0) return toast(`محاولات خاطئة كثيرة، حاول بعد ${Math.ceil(left / 1000)} ثانية`);
  const m = modal(`<h3>أدخل رمز المدير</h3>
    <form><label class="field" id="pf"><input class="pin" type="password" inputmode="numeric" maxlength="8" autocomplete="off" aria-label="رمز المدير"><small></small></label>
    <div class="acts"><button class="btn pri" type="submit">دخول</button><button class="btn" type="button" data-no>إلغاء</button></div></form>`);
  m.q('[data-no]').onclick = m.close;
  m.q('form').onsubmit = e => {
    e.preventDefault();
    const inp = m.q('input');
    if (sha256(settings.pinSalt + ':' + inp.value) === settings.pinHash) {
      admin.fails = 0; admin.unlocked = true; m.close(); fn();
      return;
    }
    admin.fails++; inp.value = '';
    if (admin.fails >= 5) {
      admin.fails = 0; admin.lockedUntil = Date.now() + 30000; m.close();
      toast('محاولات خاطئة كثيرة، حاول بعد 30 ثانية');
    } else {
      m.q('#pf').classList.add('err');
      m.q('#pf small').textContent = `رمز غير صحيح، المحاولات المتبقية: ${5 - admin.fails}`;
    }
  };
}
function createPin(title, done) {
  const m = modal(`<h3>${esc(title)}</h3><p>هذا الرمز يحمي شاشات الإدارة (الموظفون، السجل، الإعدادات). احفظه جيداً.</p>
    <form><label class="field" id="p1"><span>الرمز (4 إلى 8 أرقام)</span><input class="pin" type="password" inputmode="numeric" maxlength="8" autocomplete="off"><small></small></label>
    <label class="field" id="p2"><span>تأكيد الرمز</span><input class="pin" type="password" inputmode="numeric" maxlength="8" autocomplete="off"><small></small></label>
    <div class="acts"><button class="btn pri" type="submit">حفظ</button><button class="btn" type="button" data-no>إلغاء</button></div></form>`);
  m.q('[data-no]').onclick = m.close;
  m.q('form').onsubmit = e => {
    e.preventDefault();
    const [a, b] = [m.q('#p1 input').value, m.q('#p2 input').value];
    for (const id of ['#p1', '#p2']) { m.q(id).classList.remove('err'); m.q(id + ' small').textContent = ''; }
    if (!/^\d{4,8}$/.test(a)) { m.q('#p1').classList.add('err'); m.q('#p1 small').textContent = 'يجب أن يكون الرمز من 4 إلى 8 أرقام'; return; }
    if (a !== b) { m.q('#p2').classList.add('err'); m.q('#p2 small').textContent = 'الرمزان غير متطابقين'; return; }
    const salt = Array.from(crypto.getRandomValues(new Uint8Array(16)), x => x.toString(16).padStart(2, '0')).join('');
    settings.pinSalt = salt; settings.pinHash = sha256(salt + ':' + a); saveSettings();
    m.close(); done();
  };
}

// ------------------------------------------------------------------- views
const titles = { home: 'حضور بالوجه', add: 'إضافة موظف', emp: 'الموظفون', log: 'سجل الحضور', rep: 'التقرير الشهري' };
let current = 'home', addReturn = 'home';
function show(v) {
  current = v;
  document.body.dataset.view = v;
  document.querySelectorAll('.view').forEach(s => { s.hidden = s.id !== 'v-' + v; });
  $('#title').textContent = titles[v];
  $('#backBtn').hidden = v === 'home';
  if (v === 'home') { admin.unlocked = false; renderHome(); }
  if (v === 'emp') renderEmployees();
  if (v === 'log') renderLog();
  if (v === 'rep') renderReport();
  window.scrollTo(0, 0);
}
$('#backBtn').onclick = () => show(current === 'add' ? addReturn : 'home');

// -------------------------------------------------------------------- home
function renderHome() {
  const [s, e] = dayRange();
  const present = new Set(records.filter(r => r.type === 'IN' && r.ts >= s && r.ts < e).map(r => r.empId)).size;
  $('#sEmp').textContent = employees.length;
  $('#sIn').textContent = present;
  const todays = records.filter(r => r.ts >= s && r.ts < e);
  $('#sLate').textContent = todays.filter(r => r.late).length;
  $('#sAbs').textContent = isWorkDay(Date.now()) ? Math.max(0, employees.length - present) : '—';
  $('#hours').textContent = isWorkDay(Date.now())
    ? `الدوام الرسمي: ${fmtHHMM(settings.workStart)} – ${fmtHHMM(settings.workEnd)}`
    : 'اليوم عطلة رسمية';
}
function tickClock() {
  const now = Date.now();
  $('#clockT').textContent = fmtClock.format(now);
  $('#clockD').textContent = fmtDate.format(now);
}
tickClock(); setInterval(tickClock, 1000);
$('#inBtn').onclick = () => startAttend('IN');
$('#outBtn').onclick = () => startAttend('OUT');
$('#mAdd').onclick = () => requireAdmin(() => openAdd('home'));
$('#mEmp').onclick = () => requireAdmin(() => show('emp'));
$('#mLog').onclick = () => requireAdmin(() => show('log'));
$('#mRep').onclick = () => requireAdmin(() => show('rep'));
$('#settingsBtn').onclick = () => requireAdmin(openSettings);
function startAttend(type) {
  if (!employees.length) return toast('لا يوجد موظفون مسجلون بعد. أضف موظفاً أولاً.');
  openCamera('attend', type);
}

// ---------------------------------------------------------------- settings
function openSettings() {
  const m = modal(`<h3>الإعدادات</h3>
    <label class="field"><span>درجة التطابق المطلوبة</span>
      <div class="range"><input type="range" min="40" max="80" step="1" value="${settings.threshold}" id="thr"><b id="thrV">${settings.threshold}%</b></div></label>
    <p>قيمة أعلى = أمان أكثر لكن قد يتطلب محاولات أكثر. الافتراضي 55%.</p>
    <label class="check"><input type="checkbox" id="blk" ${settings.blink ? 'checked' : ''}>طلب رمش العين (حماية من الصور المطبوعة)</label>
    <div class="acts"><button class="btn pri" data-save>حفظ</button><button class="btn" data-pin>تغيير رمز المدير</button><button class="btn" data-no>إلغاء</button></div>
    <h3 style="margin-top:20px;font-size:16px">أوقات الدوام الرسمي</h3>
    <div class="two"><label class="field"><span>بداية الدوام</span><input type="time" id="wS" value="${settings.workStart}"></label>
    <label class="field"><span>نهاية الدوام</span><input type="time" id="wE" value="${settings.workEnd}"></label></div>
    <label class="field"><span>فترة السماح قبل احتساب التأخير (دقائق)</span><input type="number" id="wG" min="0" max="120" inputmode="numeric" value="${settings.grace}"></label>
    <span class="lbl">أيام الدوام</span>
    <div class="days">${DAY_NAMES.map((n, i) => `<label><input type="checkbox" value="${i}" ${settings.workDays.includes(i) ? 'checked' : ''}><span>${n}</span></label>`).join('')}</div>
    <small id="wErr" style="color:var(--bad)"></small>
    <div class="acts"><button class="btn pri" data-save2>حفظ</button></div>
    <h3 style="margin-top:20px;font-size:16px">النسخ الاحتياطي</h3>
    <p>البيانات محفوظة في هذا المتصفح فقط. صدّر نسخة احتياطية لنقلها لجهاز آخر.</p>
    <div class="acts" style="margin-top:6px"><button class="btn" data-exp>تصدير نسخة</button><button class="btn" data-imp>استيراد نسخة</button>
    <input type="file" accept=".json,application/json" hidden></div>`);
  m.q('#thr').oninput = e => { m.q('#thrV').textContent = e.target.value + '%'; };
  m.q('[data-save]').onclick = () => {
    const wS = m.q('#wS').value, wE = m.q('#wE').value, wG = Math.round(+m.q('#wG').value);
    const days = [...m.el.querySelectorAll('.days input:checked')].map(i => +i.value);
    let err = '';
    if (!/^\d\d:\d\d$/.test(wS) || !/^\d\d:\d\d$/.test(wE)) err = 'أدخل بداية ونهاية الدوام';
    else if (wE <= wS) err = 'يجب أن تكون نهاية الدوام بعد بدايته';
    else if (!(wG >= 0 && wG <= 120)) err = 'فترة السماح يجب أن تكون بين 0 و 120 دقيقة';
    else if (!days.length) err = 'اختر يوم دوام واحداً على الأقل';
    if (err) { m.q('#wErr').textContent = err; return; }
    settings.threshold = +m.q('#thr').value; settings.blink = m.q('#blk').checked;
    Object.assign(settings, { workStart: wS, workEnd: wE, grace: wG, workDays: days });
    saveSettings(); m.close(); renderHome(); toast('تم حفظ الإعدادات');
  };
  m.q('[data-save2]').onclick = () => m.q('[data-save]').click();
  m.q('[data-no]').onclick = m.close;
  m.q('[data-pin]').onclick = () => { m.close(); createPin('رمز المدير الجديد', () => toast('تم تغيير رمز المدير')); };
  m.q('[data-exp]').onclick = () => download(`face-attendance-backup-${dateKey(Date.now())}.json`,
    JSON.stringify({ app: 'face-attendance', version: 1, employees, records }), 'application/json');
  const file = m.q('input[type=file]');
  m.q('[data-imp]').onclick = () => file.click();
  file.onchange = async () => {
    try {
      const data = JSON.parse(await file.files[0].text());
      if (!Array.isArray(data.employees) || !Array.isArray(data.records)) throw new Error('bad');
      m.close();
      confirmBox('استيراد نسخة', `سيتم استبدال البيانات الحالية بـ ${data.employees.length} موظف و ${data.records.length} سجل.`, 'استيراد', () => {
        employees = data.employees; records = data.records; saveEmployees(); saveRecords(); renderHome(); toast('تم الاستيراد');
      });
    } catch { toast('ملف غير صالح'); }
  };
}
function download(name, text, type) {
  const url = URL.createObjectURL(new Blob([text], { type }));
  const a = document.createElement('a'); a.href = url; a.download = name;
  document.body.appendChild(a); a.click(); a.remove();
  setTimeout(() => URL.revokeObjectURL(url), 2000);
}

// ------------------------------------------------------------ add employee
let pendingFace = null; // {desc, photo}
function openAdd(from) {
  addReturn = from; pendingFace = null;
  $('#addForm').reset();
  document.querySelectorAll('#addForm .field').forEach(f => { f.classList.remove('err'); const s = f.querySelector('small'); if (s) s.textContent = ''; });
  setAddFace(null);
  show('add');
}
function setAddFace(face) {
  pendingFace = face;
  const box = $('#addFace');
  if (face) {
    box.innerHTML = `<img alt="" src="${face.photo}">`;
    $('#addFaceMsg').textContent = 'تم التقاط بصمة الوجه ✓';
    $('#addFaceMsg').style.color = 'var(--ok)';
    $('#captureBtn').textContent = 'إعادة الالتقاط';
  } else {
    box.innerHTML = '<svg viewBox="0 0 24 24"><path d="M12 12a4 4 0 1 0 0-8 4 4 0 0 0 0 8zm0 2c-2.67 0-8 1.34-8 4v2h16v-2c0-2.66-5.33-4-8-4z"/></svg>';
    $('#addFaceMsg').textContent = 'لم يتم التقاط بصمة الوجه بعد';
    $('#addFaceMsg').style.color = '';
    $('#captureBtn').textContent = 'التقاط بصمة الوجه';
  }
}
$('#captureBtn').onclick = () => openCamera('enroll');
$('#addForm').onsubmit = e => {
  e.preventDefault();
  const v = id => $(id).value.trim();
  const err = (id, msg) => { $(id).classList.toggle('err', !!msg); $(id + ' small').textContent = msg || ''; };
  const name = v('#iName'), code = v('#iCode');
  err('#fName', name ? '' : 'هذا الحقل مطلوب');
  err('#fCode', !code ? 'هذا الحقل مطلوب' : employees.some(x => x.code === code) ? 'هذا الرقم الوظيفي مستخدم مسبقاً' : '');
  if (!pendingFace) toast('يجب التقاط بصمة الوجه قبل الحفظ');
  if (!name || !code || !pendingFace || employees.some(x => x.code === code)) return;
  employees.push({ id: newId(), name, code, dept: v('#iDept'), phone: v('#iPhone'), photo: pendingFace.photo, desc: pendingFace.desc, created: Date.now() });
  if (!saveEmployees()) { employees.pop(); return; }
  toast(`تم حفظ الموظف ${name} بنجاح`);
  show(addReturn);
};

// --------------------------------------------------------------- employees
$('#empAdd').onclick = () => openAdd('emp');
function renderEmployees() {
  $('#empCount').textContent = `عدد الموظفين: ${employees.length}`;
  const list = [...employees].sort((a, b) => a.name.localeCompare(b.name, 'ar'));
  $('#empList').innerHTML = list.length ? list.map(e => `
    <div class="row"><img class="av" alt="" src="${esc(e.photo)}">
      <div class="tx"><b>${esc(e.name)}</b><span>${[e.code, e.dept, e.phone].filter(Boolean).map(esc).join(' • ')}</span></div>
      <button class="ib" data-del="${esc(e.id)}" aria-label="حذف ${esc(e.name)}" style="color:var(--bad)"><svg viewBox="0 0 24 24"><path d="M6 19a2 2 0 0 0 2 2h8a2 2 0 0 0 2-2V7H6zM19 4h-3.5l-1-1h-5l-1 1H5v2h14z"/></svg></button>
    </div>`).join('') : '<div class="empty">لا يوجد موظفون مسجلون بعد.</div>';
}
$('#empList').onclick = e => {
  const id = e.target.closest('[data-del]')?.dataset.del;
  const emp = employees.find(x => x.id === id);
  if (!emp) return;
  confirmBox('حذف موظف', `هل تريد حذف ${emp.name} وكل سجلات حضوره؟`, 'حذف', () => {
    employees = employees.filter(x => x.id !== id); records = records.filter(r => r.empId !== id);
    saveEmployees(); saveRecords(); renderEmployees();
  });
};

// --------------------------------------------------------------------- log
let logDay = Date.now();
function dayRecords() {
  const [s, e] = dayRange(logDay);
  const byId = Object.fromEntries(employees.map(x => [x.id, x]));
  return records.filter(r => r.ts >= s && r.ts < e && byId[r.empId]).map(r => ({ ...r, emp: byId[r.empId] }));
}
function renderLog() {
  $('#dPick').textContent = fmtDate.format(logDay);
  const list = dayRecords().sort((a, b) => b.ts - a.ts);
  const ins = list.filter(r => r.type === 'IN').length;
  const lates = list.filter(r => r.late).length, earlies = list.filter(r => r.early).length;
  $('#logSum').textContent = `حضور: ${ins}  •  انصراف: ${list.length - ins}  •  متأخر: ${lates}  •  انصراف مبكر: ${earlies}`
    + (isWorkDay(logDay) ? '' : '  •  عطلة');
  $('#logList').innerHTML = list.length ? list.map(r => `
    <div class="row"><span class="badge ${r.type}">${r.type === 'IN' ? 'حضور' : 'انصراف'}</span>
      <div class="tx"><b>${esc(r.emp.name)}</b><span>${esc(r.emp.code)}</span>
        ${r.late ? `<em class="flag">متأخر ${fmtMin(r.late)}</em>` : ''}${r.early ? `<em class="flag">انصراف مبكر ${fmtMin(r.early)}</em>` : ''}${r.offDay ? '<em class="flag off">يوم عطلة</em>' : ''}</div>
      <div class="tm"><b>${fmtTime.format(r.ts)}</b><span>تطابق ${Math.round(r.sim * 100)}%</span></div>
    </div>`).join('') : '<div class="empty">لا توجد سجلات في هذا اليوم</div>';
}
const shiftDay = n => { const d = new Date(logDay); d.setDate(d.getDate() + n); logDay = d.getTime(); renderLog(); };
$('#dPrev').onclick = () => shiftDay(-1);
$('#dNext').onclick = () => shiftDay(1);
$('#dPick').onclick = () => { const i = $('#dInput'); i.value = dateKey(logDay); i.showPicker ? i.showPicker() : i.click(); };
$('#dInput').onchange = e => { if (!e.target.value) return; const [y, m, d] = e.target.value.split('-').map(Number); logDay = new Date(y, m - 1, d, 12).getTime(); renderLog(); };
$('#csvBtn').onclick = () => {
  const list = dayRecords().sort((a, b) => a.ts - b.ts);
  if (!list.length) return toast('لا توجد سجلات في هذا اليوم');
  const q = s => '"' + String(s).replace(/"/g, '""') + '"';
  const rows = [['الاسم', 'الرقم الوظيفي', 'القسم', 'النوع', 'الوقت', 'التأخير (دقيقة)', 'الانصراف المبكر (دقيقة)', 'ملاحظة', 'نسبة التطابق']]
    .concat(list.map(r => [r.emp.name, r.emp.code, r.emp.dept || '', r.type === 'IN' ? 'حضور' : 'انصراف', isoLocal(r.ts),
      r.late || 0, r.early || 0, r.offDay ? 'يوم عطلة' : r.late ? 'متأخر' : r.early ? 'انصراف مبكر' : '', Math.round(r.sim * 100) + '%']));
  download(`attendance_${dateKey(logDay)}.csv`, '﻿' + rows.map(r => r.map(q).join(',')).join('\n'), 'text/csv');
};

// ---------------------------------------------------------- monthly report
const fmtMonth = new Intl.DateTimeFormat('ar', { month: 'long', year: 'numeric' });
const fmtDay = new Intl.DateTimeFormat('ar', { weekday: 'long', day: 'numeric', month: 'numeric' });
const hm = min => `${Math.floor(min / 60)}:${pad(min % 60)}`;
const workMinutes = () => Math.max(0, (atTime(0, settings.workEnd) - atTime(0, settings.workStart)) / 60000);
let repMonth = (() => { const d = new Date(); return new Date(d.getFullYear(), d.getMonth(), 1).getTime(); })();

/**
 * Per-employee figures for the month that starts at monthTs, day by day.
 * Hours worked = sum of check-in → check-out pairs; lateness/early leave come from the
 * values saved with each record. Absence counts only work days that have already ended,
 * from the day the employee was added.
 */
function monthReport(monthTs) {
  const m0 = new Date(monthTs), y = m0.getFullYear(), mo = m0.getMonth();
  const days = new Date(y, mo + 1, 0).getDate();
  const now = Date.now(), [todayS] = dayRange(now);
  const todayOver = now > atTime(now, settings.workEnd);
  return employees.map(emp => {
    const createdDay = dayRange(emp.created || 0)[0];
    const recs = records.filter(r => r.empId === emp.id).sort((a, b) => a.ts - b.ts);
    const t = { workDays: 0, present: 0, absent: 0, workedMin: 0, lateCount: 0, lateMin: 0, earlyCount: 0, earlyMin: 0, missingOut: 0 };
    const rows = [];
    for (let d = 1; d <= days; d++) {
      const [s, e] = dayRange(new Date(y, mo, d, 12).getTime());
      if (s > now) break;
      const work = isWorkDay(s);
      const counted = work && s >= createdDay && (s < todayS || todayOver);
      if (counted) t.workDays++;
      const dr = recs.filter(r => r.ts >= s && r.ts < e);
      if (!dr.length) {
        if (counted) { t.absent++; rows.push({ s, status: 'absent' }); }
        else if (!work && s >= createdDay) rows.push({ s, status: 'offday' });
        continue;
      }
      let open = null, worked = 0, firstIn = null, lastOut = null, late = 0, early = 0;
      for (const r of dr) {
        if (r.type === 'IN') {
          if (open === null) open = r.ts;
          if (firstIn === null) firstIn = r.ts;
          if (r.late) late = r.late;
        } else {
          if (open !== null) { worked += r.ts - open; open = null; }
          lastOut = r.ts; early = r.early || 0; // the last check-out of the day counts
        }
      }
      worked = Math.round(worked / 60000);
      const missing = open !== null && s < todayS;
      t.present++; t.workedMin += worked;
      if (late) { t.lateCount++; t.lateMin += late; }
      if (early) { t.earlyCount++; t.earlyMin += early; }
      if (missing) t.missingOut++;
      rows.push({ s, status: work ? 'present' : 'offwork', firstIn, lastOut, worked, late, early, missing, stillIn: open !== null && s === todayS });
    }
    return { emp, rows, t, requiredMin: t.workDays * workMinutes() };
  });
}
const STATUS = { present: 'حاضر', absent: 'غائب', offday: 'عطلة', offwork: 'حضور في يوم عطلة' };
function dayNote(r) {
  return [r.late ? `متأخر ${fmtMin(r.late)}` : '', r.early ? `انصراف مبكر ${fmtMin(r.early)}` : '',
    r.missing ? 'لم يسجل انصراف' : '', r.stillIn ? 'ما زال في الدوام' : ''].filter(Boolean).join('، ');
}
let repData = [];
function renderReport() {
  $('#mPick').textContent = fmtMonth.format(repMonth);
  repData = monthReport(repMonth).sort((a, b) => a.emp.name.localeCompare(b.emp.name, 'ar'));
  const tot = repData.reduce((a, x) => ({ late: a.late + x.t.lateCount, abs: a.abs + x.t.absent, min: a.min + x.t.workedMin }), { late: 0, abs: 0, min: 0 });
  $('#repSum').textContent = repData.length
    ? `أيام الدوام: ${repData[0] ? Math.max(...repData.map(x => x.t.workDays)) : 0}  •  ساعات العمل: ${hm(tot.min)}  •  حالات التأخير: ${tot.late}  •  أيام الغياب: ${tot.abs}`
    : '';
  $('#repList').innerHTML = repData.length ? repData.map((x, i) => {
    const t = x.t, pct = x.requiredMin ? Math.min(100, Math.round(t.workedMin / x.requiredMin * 100)) : 0;
    return `<details class="rep"><summary>
      <img class="av" alt="" src="${esc(x.emp.photo)}">
      <div class="tx"><b>${esc(x.emp.name)}</b><span>${[x.emp.code, x.emp.dept].filter(Boolean).map(esc).join(' • ')}</span>
        <div class="bar" title="نسبة ساعات العمل من المطلوب"><i style="width:${pct}%"></i></div></div>
      <div class="kpis">
        <div><b>${t.present}/${t.workDays}</b><span>حضور</span></div>
        <div><b class="${t.absent ? 'bad' : ''}">${t.absent}</b><span>غياب</span></div>
        <div><b>${hm(t.workedMin)}</b><span>ساعات من ${hm(x.requiredMin)}</span></div>
        <div><b class="${t.lateCount ? 'warn' : ''}">${t.lateCount}</b><span>تأخير${t.lateMin ? ` (${hm(t.lateMin)})` : ''}</span></div>
        <div><b class="${t.earlyCount ? 'warn' : ''}">${t.earlyCount}</b><span>انصراف مبكر${t.earlyMin ? ` (${hm(t.earlyMin)})` : ''}</span></div>
        <div><b class="${t.missingOut ? 'warn' : ''}">${t.missingOut}</b><span>بدون انصراف</span></div>
      </div></summary>
      <div class="scroll"><table class="days-t"><thead><tr><th>اليوم</th><th>الحالة</th><th>الحضور</th><th>الانصراف</th><th>الساعات</th><th>ملاحظات</th></tr></thead><tbody>
      ${x.rows.map(r => `<tr class="st-${r.status}"><td>${fmtDay.format(r.s)}</td><td>${STATUS[r.status]}</td>
        <td>${r.firstIn ? fmtTime.format(r.firstIn) : '—'}</td><td>${r.lastOut ? fmtTime.format(r.lastOut) : '—'}</td>
        <td class="num">${r.status === 'present' || r.status === 'offwork' ? hm(r.worked) : '—'}</td><td>${esc(dayNote(r))}</td></tr>`).join('') || '<tr><td colspan="6">لا توجد أيام بعد في هذا الشهر</td></tr>'}
      </tbody></table></div>
      <button class="btn mt" data-csv="${i}">تصدير تفاصيل ${esc(x.emp.name)} CSV</button>
    </details>`;
  }).join('') : '<div class="empty">لا يوجد موظفون مسجلون بعد.</div>';
}
const shiftMonth = n => { const d = new Date(repMonth); d.setMonth(d.getMonth() + n); repMonth = d.getTime(); renderReport(); };
$('#mPrev').onclick = () => shiftMonth(-1);
$('#mNext').onclick = () => shiftMonth(1);
$('#mPick').onclick = () => { const i = $('#mInput'); i.value = dateKey(repMonth).slice(0, 7); i.showPicker ? i.showPicker() : i.click(); };
$('#mInput').onchange = e => { if (!e.target.value) return; const [y, m] = e.target.value.split('-').map(Number); repMonth = new Date(y, m - 1, 1).getTime(); renderReport(); };
const csvText = rows => '﻿' + rows.map(r => r.map(v => '"' + String(v).replace(/"/g, '""') + '"').join(',')).join('\n');
const monthKey = () => dateKey(repMonth).slice(0, 7);
$('#repCsv').onclick = () => {
  if (!repData.length) return toast('لا يوجد موظفون');
  download(`monthly_report_${monthKey()}.csv`, csvText([
    ['الاسم', 'الرقم الوظيفي', 'القسم', 'أيام الدوام', 'أيام الحضور', 'أيام الغياب', 'ساعات العمل', 'الساعات المطلوبة',
      'مرات التأخير', 'مجموع التأخير (دقيقة)', 'مرات الانصراف المبكر', 'مجموع الانصراف المبكر (دقيقة)', 'أيام بدون انصراف'],
    ...repData.map(x => [x.emp.name, x.emp.code, x.emp.dept || '', x.t.workDays, x.t.present, x.t.absent, hm(x.t.workedMin), hm(x.requiredMin),
      x.t.lateCount, x.t.lateMin, x.t.earlyCount, x.t.earlyMin, x.t.missingOut]),
  ]), 'text/csv');
};
$('#repList').onclick = e => {
  const i = e.target.closest('[data-csv]')?.dataset.csv;
  if (i === undefined) return;
  const x = repData[+i];
  download(`report_${x.emp.code}_${monthKey()}.csv`, csvText([
    ['التاريخ', 'الحالة', 'الحضور', 'الانصراف', 'ساعات العمل', 'التأخير (دقيقة)', 'الانصراف المبكر (دقيقة)', 'ملاحظات'],
    ...x.rows.map(r => [dateKey(r.s), STATUS[r.status], r.firstIn ? isoLocal(r.firstIn).slice(11, 16) : '', r.lastOut ? isoLocal(r.lastOut).slice(11, 16) : '',
      r.worked != null ? hm(r.worked) : '', r.late || 0, r.early || 0, dayNote(r)]),
  ]), 'text/csv');
};

// ------------------------------------------------------------ face models
let modelsReady = null;
let loadPct = 0;
function showLoad(pct) {
  loadPct = pct;
  $('#loading').textContent = `جاري تحميل نموذج الوجه… ${pct}%`;
  if (!$('#cam').hidden && !cam.running) setStatus(`جاري تحميل نموذج التعرف على الوجه… ${pct}%`);
}
// Model weights: binary files from models/ (website), or the copy embedded in lib/models.js
// when the page is opened straight from disk, where fetch() is not allowed.
async function fetchWeights() {
  const man = await (await fetch('models/manifest.json', { cache: 'no-cache' })).json();
  const total = Object.values(man).reduce((s, m) => s + m.size, 0);
  let done = 0;
  const out = {};
  for (const [net, m] of Object.entries(man)) {
    const res = await fetch('models/' + m.file);
    if (!res.ok) throw new Error(`HTTP ${res.status} ${m.file}`);
    const reader = res.body.getReader(), chunks = [];
    let got = 0;
    for (;;) {
      const { done: end, value } = await reader.read();
      if (end) break;
      chunks.push(value); got += value.length;
      showLoad(Math.min(99, Math.round((done + got) / total * 100)));
    }
    const buf = new Uint8Array(got);
    let o = 0; for (const c of chunks) { buf.set(c, o); o += c.length; }
    if (got !== m.size) throw new Error(`incomplete ${m.file} (${got}/${m.size})`);
    done += m.size;
    out[net] = { weights: m.weights, buffer: buf.buffer };
  }
  return out;
}
function loadScript(src) {
  return new Promise((ok, fail) => {
    const s = document.createElement('script');
    s.src = src; s.onload = ok; s.onerror = () => fail(new Error('cannot load ' + src));
    document.head.appendChild(s);
  });
}
async function embeddedWeights() {
  if (!window.FACE_MODELS) await loadScript('lib/models.js');
  const out = {};
  for (const [net, m] of Object.entries(window.FACE_MODELS)) {
    const bin = atob(m.data), bytes = new Uint8Array(bin.length);
    for (let i = 0; i < bin.length; i++) bytes[i] = bin.charCodeAt(i);
    out[net] = { weights: m.weights, buffer: bytes.buffer };
    await sleep(0);
  }
  return out;
}
async function initNets(weights, backend) {
  const tf = faceapi.tf;
  if (!(await tf.setBackend(backend))) throw new Error('backend ' + backend + ' unavailable');
  await tf.ready();
  for (const [net, w] of Object.entries(weights)) {
    try { faceapi.nets[net].dispose(); } catch { /* not loaded yet */ }
    await faceapi.nets[net].loadFromWeightMap(tf.io.decodeWeights(w.buffer.slice(0), w.weights));
  }
  // Warm-up: run every network once so a backend that cannot run them fails here, not later.
  const c = document.createElement('canvas'); c.width = c.height = 160;
  c.getContext('2d').fillRect(0, 0, 160, 160);
  await faceapi.detectAllFaces(c, detOpts());
  await faceapi.nets.faceLandmark68Net.detectLandmarks(c);
  await faceapi.nets.faceRecognitionNet.computeFaceDescriptor(c);
}
function loadModels() {
  if (!modelsReady) modelsReady = (async () => {
    showLoad(0);
    let weights;
    try { weights = await fetchWeights(); } catch (e) { console.warn('model fetch failed, using embedded copy', e); weights = await embeddedWeights(); }
    showLoad(100);
    let lastErr;
    for (const backend of ['webgl', 'cpu']) {
      try { await initNets(weights, backend); lastErr = null; break; }
      catch (e) { console.warn('backend failed:', backend, e); lastErr = e; }
    }
    if (lastErr) throw lastErr;
    $('#loading').hidden = true;
  })().catch(e => {
    console.error(e);
    modelsReady = null;
    $('#loading').textContent = 'تعذر تحميل نموذج الوجه';
    throw e;
  });
  return modelsReady;
}
const detOpts = () => new faceapi.TinyFaceDetectorOptions({ inputSize: 416, scoreThreshold: 0.4 });

const dist = (a, b) => { let s = 0; for (let i = 0; i < a.length; i++) { const d = a[i] - b[i]; s += d * d; } return Math.sqrt(s); };
const similarity = (a, b) => Math.max(0, 1 - dist(a, b));
function bestMatch(desc) {
  let best = null;
  for (const e of employees) {
    const sim = similarity(desc, e.desc);
    if (!best || sim > best.sim) best = { emp: e, sim };
  }
  return best;
}
const pt = (a, b) => Math.hypot(a.x - b.x, a.y - b.y);
function eyeOpenness(lm) {
  const ear = e => (pt(e[1], e[5]) + pt(e[2], e[4])) / (2 * pt(e[0], e[3]));
  return (ear(lm.getLeftEye()) + ear(lm.getRightEye())) / 2;
}
// How far the head is turned left/right: the nose tip's offset from the eyes' midpoint,
// measured along the eye line (so a tilted but frontal head still counts as straight).
function yaw(lm) {
  const p = lm.positions, l = p[36], r = p[45], nose = p[30];
  const ex = r.x - l.x, ey = r.y - l.y, len2 = ex * ex + ey * ey;
  const nx = nose.x - (l.x + r.x) / 2, ny = nose.y - (l.y + r.y) / 2;
  return (nx * ex + ny * ey) / len2;
}

// ------------------------------------------------------------------ camera
const ENROLL_SAMPLES = 5, CONFIRM_FRAMES = 3;
const video = $('#video');
const cam = { running: false, stream: null, mode: null, type: null, st: null, autoClose: 0, lastStatus: '' };
function resetTrack() {
  const st = cam.st;
  st.cand = null; st.hits = 0; st.sim = 0; st.confirmed = null; st.closedSeen = false; st.unknown = 0;
  st.earMax = 0; st.missSince = 0;
  if (st.samples.length) { st.samples = []; st.photo = null; setProgress(0); }
}
// The detector sometimes misses a face for a frame or two: only start over when
// the face has really been gone (or crowded) for a moment.
function faceLost(msg, bad) {
  const st = cam.st;
  if (!st.missSince) st.missSince = Date.now();
  if (Date.now() - st.missSince > 1200) { resetTrack(); setStatus(msg, bad); }
}
function setStatus(msg, bad) {
  if (msg === cam.lastStatus) return;
  cam.lastStatus = msg;
  $('#camStatus').textContent = msg;
  drawOverlay(bad ? '#ff5252' : '#ffffff');
}
function setProgress(n) { $('#prog i').style.width = (n / ENROLL_SAMPLES * 100) + '%'; }
function drawOverlay(color) {
  const s = $('#ov'), W = s.clientWidth, H = s.clientHeight;
  const ow = Math.min(W * 0.72, H * 0.5), oh = ow * 1.3, cx = W / 2, cy = H * 0.44;
  s.innerHTML = `<defs><mask id="m"><rect width="${W}" height="${H}" fill="#fff"/><ellipse cx="${cx}" cy="${cy}" rx="${ow / 2}" ry="${oh / 2}" fill="#000"/></mask></defs>
    <rect width="${W}" height="${H}" fill="rgba(0,0,0,.55)" mask="url(#m)"/>
    <ellipse cx="${cx}" cy="${cy}" rx="${ow / 2}" ry="${oh / 2}" fill="none" stroke="${color}" stroke-width="5"/>`;
}
const ovObserver = new ResizeObserver(() => { if (!$('#cam').hidden) drawOverlay('#ffffff'); });
ovObserver.observe($('#ov'));

async function openCamera(mode, type) {
  Object.assign(cam, { mode, type, lastStatus: '', startedAt: 0, tipShown: false, st: { samples: [], photo: null, last: 0 } });
  resetTrack();
  $('#cam').hidden = false; $('#result').hidden = true;
  $('#camTitle').textContent = mode === 'enroll' ? 'تسجيل بصمة الوجه' : type === 'IN' ? 'تسجيل حضور' : 'تسجيل انصراف';
  $('#prog').hidden = mode !== 'enroll'; setProgress(0);
  drawOverlay('#ffffff');
  setStatus('جاري تحميل نموذج التعرف على الوجه…');
  try { await loadModels(); } catch (e) {
    return setStatus('تعذر تحميل نموذج التعرف على الوجه. تأكد من الإنترنت ثم أغلق وأعد المحاولة.\n(' + (e && e.message || e) + ')', true);
  }
  if ($('#cam').hidden) return;
  setStatus('جاري تشغيل الكاميرا…');
  try {
    cam.stream = await navigator.mediaDevices.getUserMedia({ video: { facingMode: 'user', width: { ideal: 640 }, height: { ideal: 480 } }, audio: false });
  } catch (e) {
    console.error(e);
    return setStatus(e && e.name === 'NotAllowedError' ? 'يجب السماح للمتصفح باستخدام الكاميرا (من أيقونة القفل بجانب العنوان)' : 'تعذر تشغيل الكاميرا', true);
  }
  if ($('#cam').hidden) { cam.stream.getTracks().forEach(t => t.stop()); return; }
  video.srcObject = cam.stream;
  await video.play().catch(() => {});
  cam.running = true;
  cam.startedAt = Date.now();
  setStatus('ضع وجهك داخل الإطار');
  loop();
}
function closeCamera() {
  cam.running = false;
  clearTimeout(cam.autoClose);
  cam.stream?.getTracks().forEach(t => t.stop());
  cam.stream = null; video.srcObject = null;
  $('#cam').hidden = true;
  if (current === 'home') renderHome();
}
$('#camClose').onclick = closeCamera;
$('#rDone').onclick = closeCamera;
document.addEventListener('keydown', e => { if (e.key === 'Escape' && !$('#cam').hidden && !document.querySelector('.scrim')) closeCamera(); });

async function loop() {
  while (cam.running) {
    const t0 = performance.now();
    try { await tick(); } catch (e) { console.error(e); }
    await sleep(Math.max(0, 50 - (performance.now() - t0)));
  }
}
async function tick() {
  if (video.readyState < 2) return;
  if (cam.mode === 'enroll' && Date.now() - cam.startedAt > 20000 && !cam.st.samples.length && !cam.tipShown) {
    cam.tipShown = true;
    toast('نصيحة: اجلس في مكان جيد الإضاءة، وانظر مباشرة للكاميرا، واجعل وجهك داخل الإطار.');
  }
  const st = cam.st;
  const needDesc = !(cam.mode === 'attend' && st.confirmed);
  const task = faceapi.detectAllFaces(video, detOpts()).withFaceLandmarks();
  const res = needDesc ? await task.withFaceDescriptors() : await task;
  if (!cam.running) return;
  if (!res.length) return faceLost('ضع وجهك داخل الإطار');
  // With several faces, use the largest one (the person standing in front of the camera).
  const r = res.reduce((a, b) => (b.detection.box.area > a.detection.box.area ? b : a));
  const box = r.detection.box;
  if (res.length > 1 && res.some(o => o !== r && o.detection.box.area > box.area * 0.6))
    return faceLost('يوجد أكثر من وجه، يجب أن يظهر شخص واحد فقط', true);
  st.missSince = 0;
  if (box.width < video.videoWidth * 0.1) return setStatus('اقترب من الكاميرا');
  if (Math.abs(yaw(r.landmarks)) > 0.35) return setStatus('انظر مباشرة إلى الكاميرا');
  // Eyes count as closed relative to this person's own open-eye level (works for all eye shapes).
  const ear = eyeOpenness(r.landmarks);
  st.earMax = Math.max(st.earMax * 0.995, ear);
  const closed = st.earMax > 0 && ear < st.earMax * 0.65;
  if (cam.mode === 'enroll') enrollStep(r, closed); else attendStep(r, closed);
}

function cropPhoto(box) {
  const size = Math.max(box.width, box.height) * 1.5;
  const sx = Math.max(0, box.x + box.width / 2 - size / 2), sy = Math.max(0, box.y + box.height / 2 - size / 2);
  const c = document.createElement('canvas'); c.width = c.height = 200;
  const g = c.getContext('2d');
  g.translate(200, 0); g.scale(-1, 1); // match the mirrored preview
  g.drawImage(video, sx, sy, Math.min(size, video.videoWidth - sx), Math.min(size, video.videoHeight - sy), 0, 0, 200, 200);
  return c.toDataURL('image/jpeg', 0.85);
}

function enrollStep(r, closed) {
  const st = cam.st;
  if (Date.now() - st.last < 300) return;
  if (closed) return setStatus('افتح عينيك وانظر إلى الكاميرا');
  st.last = Date.now();
  const desc = Array.from(r.descriptor);
  if (!st.samples.length) {
    const m = bestMatch(desc);
    if (m && m.sim >= settings.threshold / 100) {
      cam.running = false;
      return showResult(m.emp, `هذا الوجه مسجل مسبقاً للموظف: ${m.emp.name}`, false);
    }
    st.photo = cropPhoto(r.detection.box);
  }
  st.samples.push(desc);
  setProgress(st.samples.length);
  setStatus(`جاري الالتقاط ${st.samples.length} من ${ENROLL_SAMPLES}… لا تتحرك`);
  if (st.samples.length < ENROLL_SAMPLES) return;
  const avg = list => list[0].map((_, i) => list.reduce((s, d) => s + d[i], 0) / list.length);
  // Drop an odd sample (blur, movement) instead of starting over; restart only if most disagree.
  let mean = avg(st.samples);
  const good = st.samples.filter(d => dist(d, mean) <= 0.45);
  if (good.length < 3) {
    st.samples = []; setProgress(0);
    return setStatus('الصور غير متطابقة، ثبّت رأسك وحاول مجدداً', true);
  }
  mean = avg(good);
  beep(true);
  const photo = st.photo;
  closeCamera();
  setAddFace({ desc: mean, photo });
  toast('تم التقاط الوجه ✓ أكمل البيانات ثم اضغط «حفظ الموظف»');
  setTimeout(() => $('#iName').focus(), 100);
}

function attendStep(r, closed) {
  const st = cam.st;
  if (closed) { st.closedSeen = true; return; }
  if (!st.confirmed) {
    const m = bestMatch(Array.from(r.descriptor));
    if (!m || m.sim < settings.threshold / 100) {
      st.cand = null; st.hits = 0; st.unknown++;
      return setStatus(st.unknown >= 6 ? 'الوجه غير مسجل في النظام' : 'جاري التعرف على الوجه…', st.unknown >= 6);
    }
    st.unknown = 0;
    if (st.cand === m.emp.id) { st.hits++; st.sim = Math.max(st.sim, m.sim); } else { st.cand = m.emp.id; st.hits = 1; st.sim = m.sim; }
    if (st.hits < CONFIRM_FRAMES) return setStatus('جاري التعرف على الوجه…');
    st.confirmed = m.emp;
  }
  if (settings.blink && !st.closedSeen) return setStatus(`مرحباً ${st.confirmed.name}، رمش بعينيك للتأكيد`);
  cam.running = false;
  recordAttendance(st.confirmed, st.sim);
}

function recordAttendance(emp, sim) {
  const now = Date.now(), [s, e] = dayRange(now);
  const last = records.filter(r => r.empId === emp.id && r.ts >= s && r.ts < e).sort((a, b) => b.ts - a.ts)[0];
  let error = null;
  if (cam.type === 'IN' && last?.type === 'IN') error = `تم تسجيل حضورك اليوم مسبقاً الساعة ${fmtTime.format(last.ts)}`;
  if (cam.type === 'OUT') {
    if (!last) error = 'لا يوجد تسجيل حضور لك اليوم، سجّل الحضور أولاً';
    else if (last.type === 'OUT') error = `تم تسجيل انصرافك مسبقاً الساعة ${fmtTime.format(last.ts)}`;
  }
  let note = '', warn = false;
  if (!error) {
    const firstIn = !records.some(r => r.empId === emp.id && r.type === 'IN' && r.ts >= s && r.ts < e);
    const p = punctuality(cam.type, now, firstIn);
    records.push({ id: newId(), empId: emp.id, type: cam.type, ts: now, sim: Math.round(sim * 1000) / 1000, ...p });
    if (!saveRecords()) { records.pop(); error = 'تعذر حفظ السجل'; }
    if (p.late) { note = `متأخر ${fmtMin(p.late)} عن بداية الدوام (${fmtHHMM(settings.workStart)})`; warn = true; }
    else if (p.early) { note = `انصراف قبل نهاية الدوام (${fmtHHMM(settings.workEnd)}) بـ ${fmtMin(p.early)}`; warn = true; }
    else if (p.offDay) note = 'اليوم ليس من أيام الدوام الرسمي';
    else if (cam.type === 'IN' && firstIn) note = 'في الوقت المحدد ✓';
  }
  showResult(emp, error || `تم تسجيل ${cam.type === 'IN' ? 'الحضور' : 'الانصراف'} الساعة ${fmtTime.format(now)}`, !error, note, warn);
}

function showResult(emp, msg, ok, note = '', warn = false) {
  beep(ok);
  const color = ok ? 'var(--ok)' : 'var(--bad)';
  drawOverlay(ok ? '#2ecc71' : '#ff5252');
  $('#camStatus').textContent = '';
  $('#rPhoto').src = emp.photo || '';
  $('#rName').textContent = emp.name;
  $('#rInfo').textContent = [emp.code, emp.dept].filter(Boolean).join(' • ');
  $('#rMsg').textContent = msg; $('#rMsg').style.color = color;
  $('#rNote').textContent = note; $('#rNote').hidden = !note;
  $('#rNote').className = 'note2' + (warn ? ' warn' : '');
  $('#result').hidden = false;
  $('#rDone').focus();
  if (ok) cam.autoClose = setTimeout(closeCamera, warn ? 6000 : 3500);
}

let audioCtx;
function beep(ok) {
  try {
    audioCtx = audioCtx || new AudioContext();
    const o = audioCtx.createOscillator(), g = audioCtx.createGain();
    o.frequency.value = ok ? 880 : 240; g.gain.value = 0.12;
    o.connect(g).connect(audioCtx.destination);
    o.start(); o.stop(audioCtx.currentTime + (ok ? 0.18 : 0.35));
  } catch { /* sound is optional */ }
}

// --------------------------------------------------------------------- start
if (!navigator.mediaDevices?.getUserMedia) toast('هذا المتصفح لا يدعم الكاميرا. استخدم Google Chrome.');
show('home');
setTimeout(() => loadModels().catch(() => {}), 300);
window.__faceAttendance = { get employees() { return employees; }, get records() { return records; }, settings };
}
