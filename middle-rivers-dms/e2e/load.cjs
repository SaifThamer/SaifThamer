// اختبار حمل: أجهزة متصلة لحظياً تعمل معاً بمزيج واقعي من العمليات. على خادم اختبار بقاعدة فارغة فقط.
// node load.cjs [عدد الأجهزة=60] [المدة بالثواني=30] [متوسط الفاصل بين عمليتي الجهاز بالثواني=3] ؛ DMS_SEED أمر يملأ القاعدة بعد إنشاء الحسابات.
process.env.NODE_TLS_REJECT_UNAUTHORIZED = '0'; process.removeAllListeners('warning'); process.on('warning', () => {})
const { execSync } = require('node:child_process')
const { randomUUID } = require('node:crypto')
const signalr = require('../frontend/node_modules/@microsoft/signalr')
const BASE = process.env.DMS_URL ?? 'https://localhost:8443', N = +(process.argv[2] ?? 60), SEC = +(process.argv[3] ?? 30), GAP = +(process.argv[4] ?? 3) * 1000
const stats = {}, errors = {}
const LIMIT = { 'لوحة المتابعة': 500, 'قائمة الوارد': 500, 'بحث': 1000, 'تفاصيل معاملة': 500, 'تسجيل كتاب': 500, 'إحالة': 500, 'تأكيد استلام': 500, 'رسالة': 500, 'رفع ملف 1 م.ب': 2000, 'وصول الإشعار الفوري': 1000 }
const rec = (k, ms) => (stats[k] ??= []).push(ms)

class Client {
  jar = {}; csrf = ''
  async req(method, url, body, raw) {
    const r = await fetch(BASE + '/api' + url, { method, headers: { cookie: this.cookie(), 'X-CSRF': this.csrf, ...(body !== undefined && { 'content-type': raw ? 'application/octet-stream' : 'application/json' }) }, body: body === undefined ? undefined : raw ? body : JSON.stringify(body) })
    for (const c of r.headers.getSetCookie()) { const [k, ...v] = c.split(';')[0].split('='); this.jar[k] = v.join('=') }
    const t = await r.text()
    if (!r.ok) throw new Error(`${method} ${url.split('?')[0].replace(/\d+/g, '#')} ${r.status} ${t.slice(0, 120)}`)
    return t ? JSON.parse(t) : undefined
  }
  cookie() { return Object.entries(this.jar).map(([k, v]) => k + '=' + v).join('; ') }
  async login(username, password, deviceName) { await this.req('POST', '/auth/login', { username, password, deviceName }); this.me = await this.req('GET', '/auth/me'); this.csrf = this.me.csrf }
  async timed(k, f) { const t = performance.now(); try { const r = await f(); rec(k, performance.now() - t); return r } catch (e) { errors[k + ': ' + e.message] = (errors[k + ': ' + e.message] ?? 0) + 1 } }
}
const pick = a => a[Math.floor(Math.random() * a.length)]
const book = () => ({ number: String(Math.floor(Math.random() * 1e6)), bookDate: new Date().toISOString().slice(0, 10), receivedDate: null, party: 'محافظة بابل', subject: 'كتاب اختبار الحمل', category: null, keywords: null, notes: null, priority: 'Normal', confidentiality: 'Normal', deadline: null, needsReferral: true, attachmentIds: [], coordinates: [], clientKey: randomUUID() })

;(async () => {
  const admin = new Client(), first = process.env.DMS_ADMIN_PASSWORD ?? 'Admin-Initial-1', next = 'Rafidain-Admin-26'
  await admin.login('مدير النظام', first, 'مدير'); await admin.req('POST', '/auth/password', { current: first, next }); admin.me = await admin.req('GET', '/auth/me'); admin.csrf = admin.me.csrf
  await admin.req('PUT', '/admin/settings', { 'security.device_approval': 'false' })
  const { roles } = await admin.req('GET', '/admin/roles'), role = roles.find(r => r.code === 'unit').id
  const units = (await admin.req('GET', '/directory')).filter(u => u.code !== 'IT')
  for (const u of units) { await admin.req('POST', '/admin/accounts', { unitId: u.id, username: 'حمل ' + u.code, password: 'Load-first-pass-1', roleIds: [role], maxSessions: 100, isActive: true }); const c = new Client(); await c.login('حمل ' + u.code, 'Load-first-pass-1', 'تهيئة'); await c.req('POST', '/auth/password', { current: 'Load-first-pass-1', next: 'Load-final-pass-2' }) }
  if (process.env.DMS_SEED) { console.log('تهيئة البيانات...'); execSync(process.env.DMS_SEED, { stdio: 'ignore' }) }
  const sent = new Map(), clients = []
  let t = performance.now()
  await Promise.all(Array.from({ length: N }, async (_, i) => {
    const c = new Client(), u = units[i % units.length]; c.unit = u
    await c.timed('دخول', () => c.login('حمل ' + u.code, 'Load-final-pass-2', 'جهاز ' + i)); clients.push(c)
    c.hub = new signalr.HubConnectionBuilder().withUrl(BASE + '/hub', { headers: { cookie: c.cookie() }, transport: signalr.HttpTransportType.WebSockets, skipNegotiation: true }).configureLogging(signalr.LogLevel.Critical).build()
    c.hub.on('notification', n => { const k = n.transactionId + ':' + c.unit.id; if (sent.has(k)) rec('وصول الإشعار الفوري', performance.now() - sent.get(k)) })
    await c.hub.start()
  }))
  console.log(`اتصل ${N} جهازاً خلال ${((performance.now() - t) / 1000).toFixed(1)} ث`)
  const end = Date.now() + SEC * 1000, file = Buffer.concat([Buffer.from('%PDF-1.4\n'), Buffer.alloc(1 << 20, 65)])
  await Promise.all(clients.map(async c => {
    const mine = []; let dm
    await new Promise(r => setTimeout(r, Math.random() * GAP)) // الموظفون لا يضغطون في اللحظة نفسها
    while (Date.now() < end) {
      const x = Math.random()
      if (x < .2) await c.timed('لوحة المتابعة', () => c.req('GET', '/dashboard'))
      else if (x < .42) await c.timed('قائمة الوارد', () => c.req('GET', '/books?direction=Incoming&page=' + (1 + Math.floor(Math.random() * 5))))
      else if (x < .54) await c.timed('بحث', () => c.req('GET', '/books?q=' + encodeURIComponent(pick(['ناظم 12', 'محطة ضخ', 'مناسيب المياه', 'تجاوزات 55']))))
      else if (x < .7 && mine.length) await c.timed('تفاصيل معاملة', () => c.req('GET', '/transactions/' + pick(mine)))
      else if (x < .8) { const r = await c.timed('تسجيل كتاب', () => c.req('POST', '/books/incoming', book())); if (r) {
        mine.push(r.id ?? r.transactionId); const to = pick(units.filter(u => u.id !== c.unit.id)), id = mine.at(-1)
        sent.set(id + ':' + to.id, performance.now())
        await c.timed('إحالة', () => c.req('POST', `/transactions/${id}/referrals`, { mode: 'Single', note: null, parentRecipientId: null, recipients: [{ unitId: to.id, requirement: 'المطلوب', priority: 'Normal', deadline: null, mandatory: true }], attachmentIds: [], coordinates: [], clientKey: randomUUID() }))
      } }
      else if (x < .94) { dm ??= (await c.timed('فتح محادثة', () => c.req('POST', '/conversations/direct/' + pick(units.filter(u => u.id !== c.unit.id)).id)))?.id; if (dm) await c.timed('رسالة', () => c.req('POST', `/conversations/${dm}/messages`, { body: 'رسالة اختبار', replyToId: null, attachmentIds: [], coordinate: null, clientKey: randomUUID() })) }
      else await c.timed('رفع ملف 1 م.ب', () => c.req('PUT', '/files?name=load.pdf', file, true))
      await new Promise(r => setTimeout(r, GAP * (.4 + Math.random() * 1.2)))
    }
  }))
  await new Promise(r => setTimeout(r, 500))
  const total = Object.values(stats).reduce((a, b) => a + b.length, 0); let bad = Object.keys(errors).length > 0
  console.log(`\n| العملية | العدد | الوسيط (م.ث) | 95% (م.ث) | الأقصى (م.ث) | الحد لـ 95% |\n|---|---|---|---|---|---|`)
  for (const [k, v] of Object.entries(stats)) { v.sort((a, b) => a - b); const q = p => Math.round(v[Math.min(v.length - 1, Math.floor(v.length * p))]), l = LIMIT[k]; if (l && q(.95) > l) bad = true; console.log(`| ${k} | ${v.length} | ${q(.5)} | ${q(.95)} | ${q(1)} | ${l ? l + (q(.95) > l ? ' ✗' : ' ✓') : '—'} |`) }
  console.log(`\nالمجموع ${total} عملية، ${(total / SEC).toFixed(0)} في الثانية، الأخطاء: ${Object.values(errors).reduce((a, b) => a + b, 0)}`); for (const [k, v] of Object.entries(errors)) console.log(v, k)
  for (const c of clients) await c.hub.stop()
  process.exit(bad ? 1 : 0)
})().catch(e => { console.error(e); process.exit(1) })
