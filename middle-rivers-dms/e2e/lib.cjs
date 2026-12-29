// أدوات مشتركة لاختبارات الواجهة. تعمل على خادم حقيقي بقاعدة بيانات فارغة.
const { chromium } = require('playwright')
const fs = require('node:fs')
const path = require('node:path')

const BASE = process.env.DMS_URL ?? 'https://localhost:8443'
const OUT = process.env.DMS_SHOTS ?? path.join(__dirname, 'test-results')
fs.mkdirSync(OUT, { recursive: true })
const ADMIN = { user: 'مدير النظام', initial: process.env.DMS_ADMIN_PASSWORD ?? 'Admin-Initial-1', pass: 'Rafidain-Admin-26' }
const PASS = 'Rafidain-Unit-26'

const launch = () => chromium.launch({ args: ['--use-fake-ui-for-media-stream', '--use-fake-device-for-media-stream', '--autoplay-policy=no-user-gesture-required'] })
const problems = []
async function client(browser, name, opts = {}) {
  const ctx = await browser.newContext({ ignoreHTTPSErrors: true, viewport: { width: 1440, height: 900 }, locale: 'ar-IQ', permissions: ['microphone', 'clipboard-read', 'clipboard-write'], ...opts })
  const page = await ctx.newPage()
  page.on('pageerror', e => problems.push(`${name}: ${e.message}`))
  page.on('console', m => { if (m.type() === 'error' && !/Failed to load resource|WebSocket|ERR_|HubConnection|Failed to fetch|\[20/.test(m.text())) problems.push(`${name}: ${m.text()}`) })
  page.setDefaultTimeout(6_000)
  return page
}
async function login(page, user, pass, device) {
  await page.goto(BASE)
  await page.getByLabel('اسم القسم أو الشعبة').fill(user)
  await page.getByLabel('كلمة المرور').fill(pass)
  await page.getByLabel('اسم هذا الجهاز').fill(device)
  await page.getByRole('button', { name: 'دخول' }).click()
}
async function changePassword(page, current, next) {
  await page.getByLabel('كلمة المرور الحالية').fill(current)
  await page.getByLabel('كلمة المرور الجديدة', { exact: false }).first().fill(next)
  await page.getByLabel('تأكيد كلمة المرور الجديدة').fill(next)
  await page.getByRole('button', { name: 'حفظ كلمة المرور' }).click()
}
async function go(page, name) {
  const link = page.locator('.side nav').getByRole('link', { name, includeHidden: true }).first()
  await link.waitFor({ state: 'attached' })
  if (!(await link.isVisible())) await page.locator('.side nav summary').click()
  await link.click()
}
const shot = (page, name, opts = {}) => page.screenshot({ path: path.join(OUT, name + '.png'), ...opts })
let n = 0
async function step(title, f) {
  const t = Date.now()
  try { const r = await f(); n++; console.log(`✓ ${title} (${Date.now() - t}ms)`); return r } catch (e) { console.error(`✗ ${title}\n${e.message}`); throw e }
}
const assert = (c, m) => { if (!c) throw new Error(m) }
const finish = () => { assert(problems.length === 0, 'أخطاء في المتصفح:\n' + problems.join('\n')); console.log(`اجتازت ${n} خطوة دون أخطاء في المتصفح`) }

module.exports = { BASE, OUT, ADMIN, PASS, launch, client, login, changePassword, go, shot, step, assert, finish, problems }
