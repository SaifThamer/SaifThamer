// يعمل بعد pages.cjs. DMS_STOP و DMS_START أمرا إيقاف الخادم وتشغيله.
const path = require('node:path')
const { execSync } = require('node:child_process')
const { BASE, OUT, ADMIN, launch, client, go, shot, step, assert, finish } = require('./lib.cjs')
const sh = c => { assert(c, 'حددوا DMS_STOP و DMS_START'); execSync(c, { stdio: 'ignore' }) }

;(async () => {
  const browser = await launch()
  const [admin, std] = await Promise.all(['admin', 'std'].map(k => client(browser, k, { storageState: path.join(OUT, k + '.state.json') })))
  try {
    for (const p of [admin, std]) { await p.goto(BASE); await p.getByText('متصل بالخادم').waitFor() }
    await step('كتاب يُرسل والخادم متوقف: يُسجل مرة واحدة بعد عودته', async () => {
      await go(std, 'الوارد'); await std.getByRole('button', { name: 'تسجيل كتاب وارد' }).click()
      const d = std.getByRole('dialog')
      await d.getByLabel('رقم الكتاب').fill('ط/77'); await d.getByLabel('الجهة المرسلة').fill('محافظة بابل'); await d.getByLabel('موضوع الكتاب').fill('كتاب أثناء توقف الخادم')
      sh(process.env.DMS_STOP)
      await d.getByRole('button', { name: 'تسجيل الكتاب' }).click()
      await std.getByText('انقطع الاتصال', { exact: false }).first().waitFor(); await shot(std, '50-server-down')
      sh(process.env.DMS_START)
      await std.getByRole('heading', { name: 'كتاب أثناء توقف الخادم' }).waitFor({ timeout: 15_000 })
      await std.getByText('متصل بالخادم').waitFor({ timeout: 15_000 })
      await go(std, 'الوارد'); await std.getByRole('row').filter({ hasText: 'ط/77' }).first().waitFor()
      assert(await std.getByRole('row').filter({ hasText: 'ط/77' }).count() === 1, 'تكرر الكتاب')
    })
    await step('استعادة نسخة احتياطية من الشاشة تعيد الوضع السابق وتنهي الجلسات', async () => {
      await go(admin, 'النسخ الاحتياطي')
      await admin.getByRole('button', { name: 'استعادة', exact: true }).first().click()
      const d = admin.getByRole('dialog')
      await d.getByLabel('كلمة مرور حسابكم للتأكيد').fill(ADMIN.pass); await shot(admin, '51-restore')
      await d.getByRole('button', { name: 'استعادة النسخة' }).click()
      for (const p of [admin, std]) await p.getByRole('button', { name: 'دخول' }).waitFor({ timeout: 30_000 })
    })
    await step('بعد الاستعادة: الدخول يعمل وما سُجل بعد النسخة غير موجود', async () => {
      await std.getByLabel('اسم القسم أو الشعبة').fill('قسم الدراسات والتصاميم'); await std.getByLabel('كلمة المرور').fill('Rafidain-Unit-26'); await std.getByRole('button', { name: 'دخول' }).click()
      await std.getByText('متصل بالخادم').waitFor(); await go(std, 'الوارد'); await std.getByRole('row').filter({ hasText: 'الدجيلة' }).first().waitFor()
      assert(await std.getByRole('row').filter({ hasText: 'ط/77' }).count() === 0, 'بقي كتاب سُجل بعد النسخة')
      await std.getByRole('row').filter({ hasText: 'الدجيلة' }).first().click(); await std.locator('.viewer canvas').waitFor()
    })
    finish()
  } catch (e) { await shot(admin, 'fail-admin').catch(() => {}); await shot(std, 'fail-std').catch(() => {}); process.exitCode = 1 }
  await browser.close()
})()
