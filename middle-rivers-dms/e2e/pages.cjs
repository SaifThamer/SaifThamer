// يمر على كل الشاشات بعد scenario.cjs: بيانات تجريبية، بحث، تقارير، خريطة، إدارة، نسخ احتياطي، انقطاع الشبكة، الوضع الداكن، الشاشات الصغيرة.
const path = require('node:path')
const { BASE, OUT, launch, client, go, shot, step, assert, finish } = require('./lib.cjs')

/** لا تمرير أفقي للصفحة، ولا نص خارج إطار زره. */
const overflow = p => p.evaluate(() => {
  const bad = []
  if (document.documentElement.scrollWidth > innerWidth + 1) bad.push('تمرير أفقي ' + document.documentElement.scrollWidth)
  for (const b of document.querySelectorAll('.btn, .badge, h1')) if (b.scrollWidth > b.clientWidth + 2 && b.clientWidth) bad.push(b.textContent)
  return bad
})
const check = async (p, name) => { const b = await overflow(p); assert(b.length === 0, `${name}: ${b.join(' | ')}`) }

;(async () => {
  const browser = await launch()
  const admin = await client(browser, 'admin', { storageState: path.join(OUT, 'admin.state.json') }), std = await client(browser, 'std', { storageState: path.join(OUT, 'std.state.json') })
  try {
    await step('استئناف الجلستين دون دخول جديد', async () => { for (const p of [admin, std]) { await p.goto(BASE); await p.getByText('متصل بالخادم').waitFor() } })
    await step('إنشاء البيانات التجريبية من الإعدادات', async () => {
      await go(admin, 'الإعدادات')
      await admin.getByRole('button', { name: 'إنشاء بيانات تجريبية' }).click()
      await admin.getByRole('button', { name: 'حذف البيانات التجريبية' }).waitFor({ timeout: 20_000 })
      await shot(admin, '20-settings', { fullPage: true })
    })
    await step('لوحة المتابعة', async () => { await std.reload(); await std.locator('.focus').waitFor(); await std.waitForTimeout(300); await shot(std, '21-home'); await std.getByText('الأرقام والإحصاءات').click(); await std.locator('.chart path').first().waitFor(); await std.locator('.chart svg').hover(); await std.locator('.tip').waitFor(); await shot(std, '21-dashboard'); await check(std, 'dashboard') })
    await step('الوارد مع الفلاتر والفرز', async () => {
      await go(std, 'الوارد'); await std.locator('.table tbody tr').first().waitFor(); await shot(std, '22-incoming'); await check(std, 'incoming')
      await std.getByRole('button', { name: 'عرض كل الأعمدة' }).click(); await std.getByRole('columnheader', { name: 'القسم المحيل' }).waitFor(); await std.getByRole('button', { name: 'عرض الأعمدة الأساسية' }).click()
      await std.getByRole('button', { name: 'فلاتر أخرى' }).click(); await std.getByLabel('الأهمية').waitFor()
      await std.getByRole('button', { name: 'رقم المعاملة' }).click(); await std.locator('th[aria-sort=descending]').first().waitFor()
      await std.getByLabel('الحالة').selectOption('late'); await std.waitForURL(/late=true/)
    })
    await step('الإحالات الواردة والمرسلة', async () => { await go(std, /الإحالات الداخلية/); await std.locator('.ref-list li').first().waitFor(); await shot(std, '23-referrals'); await std.getByRole('tab', { name: 'أرسلناها' }).click(); await std.waitForURL(/box=out/); await check(std, 'referrals') })
    await step('إحالة بالتتابع إلى جهتين', async () => {
      await go(std, 'الوارد'); await std.getByRole('tab', { name: 'سجلها قسمنا' }).click(); await std.waitForURL(/scope=own/); 
      // جهاز وشبكة بطيئان: صفوف الفلتر السابق يجب ألا تُفتح بدل الصفوف المطلوبة
      const cdp = await std.context().newCDPSession(std), cpu = rate => cdp.send('Emulation.setCPUThrottlingRate', { rate }); await cpu(8)
      const slow = async r => { await new Promise(f => setTimeout(f, 900)); await r.continue() }
      await std.route('**/api/books?*', slow)
      await std.getByLabel('الحالة').selectOption('open'); await std.waitForURL(/status=open/)
      await std.locator('.table tbody tr').first().click()
      await std.locator('.tx-head').getByRole('button', { name: 'إحالة' }).click(); await std.unrouteAll({ behavior: 'wait' }); await cpu(1)
      const d = std.getByRole('dialog')
      await d.getByRole('button', { name: 'إضافة جهة أخرى' }).click()
      const selects = d.getByLabel('القسم أو الشعبة'), req = d.getByLabel('المطلوب تنفيذه')
      await selects.nth(0).selectOption({ index: 1 }); await selects.nth(1).selectOption({ index: 2 }); await req.nth(0).fill('الكشف الموقعي'); await req.nth(1).fill('تقدير الكلفة')
      await d.getByText('بالتتابع').click()
      await shot(std, '24-sequential')
      await d.getByRole('button', { name: 'إرسال الإحالة' }).click()
      await std.locator('.rs-Queued').last().waitFor()
    })
    await step('البحث المركزي وحفظ البحث', async () => {
      await std.getByLabel('بحث سريع').fill('الدجيله'); await std.keyboard.press('Enter')
      await std.getByRole('row').filter({ hasText: 'الدجيلة' }).first().waitFor()
      await std.getByRole('button', { name: 'حفظ هذا البحث' }).click(); await std.getByLabel('اسم البحث').fill('مشروع الدجيلة'); await std.getByRole('button', { name: 'حفظ', exact: true }).click()
      await std.locator('.chip').waitFor(); await shot(std, '25-search'); await check(std, 'search')
    })
    await step('الخرائط: لصق نقاط وتحويلها', async () => {
      await go(std, 'الإحداثيات والخرائط'); await std.getByLabel('نظام الإحداثيات (CRS)').selectOption('EPSG:4326')
      await std.getByRole('button', { name: 'لصق قائمة' }).click(); await std.getByLabel('نقطة في كل سطر').fill('سدة الهندية, 32.728, 44.268\nسدة الكوت, 32.4937, 45.8164'); await std.getByRole('button', { name: 'إضافة القائمة' }).click()
      await std.getByLabel('النظام المطلوب').selectOption('EPSG:32638'); await std.getByRole('button', { name: /^تحويل 2/ }).click(); await std.locator('.gis table tbody tr').nth(1).waitFor(); await std.waitForTimeout(500); await shot(std, '26-gis'); await check(std, 'gis')
    })
    await step('التقارير العشرة وتصدير PDF وExcel', async () => {
      await go(admin, 'التقارير')
      const sel = admin.locator('.report-filters select').first(); await admin.waitForFunction(() => document.querySelector('.report-filters select').options.length === 10)
      for (const key of await sel.locator('option').evaluateAll(o => o.map(x => x.value))) { await sel.selectOption(key); const t = await sel.locator('option:checked').textContent(); await admin.locator('.report h2').filter({ hasText: t }).waitFor(); await check(admin, key) }
      await sel.selectOption('performance'); await admin.locator('.report .table').waitFor(); await admin.waitForTimeout(300); await shot(admin, '27-report')
      for (const f of ['PDF', 'Excel']) { const [d] = await Promise.all([admin.waitForEvent('download'), admin.getByRole('link', { name: f }).click()]); await d.saveAs(path.join(OUT, 'report.' + (f === 'PDF' ? 'pdf' : 'xlsx'))) }
    })
    await step('شاشات الإدارة', async () => {
      for (const [n, s] of [['الأقسام والشعب', 'units'], ['الحسابات والأدوار', 'accounts'], ['مراقبة الخادم', 'health'], ['سجل التدقيق', 'audit'], ['النسخ الاحتياطي', 'backup'], ['لوحة المتابعة', 'admin-home']]) { await go(admin, n); await admin.locator('main h1').filter({ hasText: n }).waitFor(); await admin.waitForTimeout(350); await shot(admin, '30-' + s); await check(admin, s) }
      await go(admin, 'الحسابات والأدوار'); await admin.getByRole('tab', { name: 'الأدوار والصلاحيات' }).click(); await admin.locator('.cards .panel').first().waitFor()
    })
    await step('نسخة احتياطية ثم اختبار استعادتها من الشاشة', async () => {
      await go(admin, 'النسخ الاحتياطي'); await admin.getByRole('button', { name: 'إنشاء نسخة الآن' }).click(); await admin.getByText('أُنشئت النسخة الاحتياطية').waitFor({ timeout: 20_000 })
      await admin.getByRole('button', { name: 'اختبار استعادة' }).first().click(); await admin.getByRole('button', { name: 'بدء الاختبار' }).click(); await admin.getByText(/نجح الاختبار/).waitFor({ timeout: 20_000 })
    })
    await step('رسالة أثناء انقطاع الشبكة تُرسل تلقائياً عند عودتها دون تكرار', async () => {
      await go(std, /المحادثات/); await std.getByRole('button', { name: 'قسم التشغيل' }).click(); await std.getByLabel('نص الرسالة').waitFor()
      await std.context().setOffline(true)
      const text = 'رسالة أثناء الانقطاع ' + Date.now()
      await std.getByLabel('نص الرسالة').fill(text); await std.keyboard.press('Enter'); await std.locator('.msg.pending').getByText('بانتظار الإرسال').waitFor(); await shot(std, '28-outbox')
      await std.context().setOffline(false)
      await std.locator('.msg.pending').waitFor({ state: 'detached', timeout: 12_000 }); await std.reload(); await std.locator('.msg').first().waitFor()
      assert((await std.locator('.msg').filter({ hasText: text }).count()) === 1, 'تكررت الرسالة')
    })
    await step('الوضع الداكن والشاشات الصغيرة', async () => {
      await std.getByRole('button', { name: 'الحساب', exact: true }).click(); await shot(std, '39-account'); await std.getByRole('button', { name: 'الوضع الداكن' }).click(); await go(std, 'لوحة المتابعة'); await std.locator('.chart path').first().waitFor(); await shot(std, '40-dark-dashboard')
      await go(std, 'الوارد'); await std.locator('.table tbody tr').first().click(); await std.locator('.tx-grid').waitFor(); await std.waitForTimeout(600); await shot(std, '41-dark-tx')
      for (const [w, h] of [[1280, 720], [1024, 768], [390, 844]]) { await std.setViewportSize({ width: w, height: h }); for (const u of ['/', '/incoming', '/referrals', '/search', '/chat', '/reports', '/calls']) { await std.goto(BASE + u); await std.getByRole('heading').first().waitFor(); await std.waitForTimeout(120); await check(std, `${w}${u}`) } }
      await std.goto(BASE); await std.locator('.focus').waitFor(); await shot(std, '42-phone')
    })
    finish()
  } catch (e) { await shot(admin, 'fail-admin').catch(() => {}); await shot(std, 'fail-std').catch(() => {}); console.log(await std.evaluate(() => location.href + '\n' + document.querySelector('main main')?.innerText.slice(0, 400)).catch(() => '')); process.exitCode = 1 }
  await browser.close()
})()
