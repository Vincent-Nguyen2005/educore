import { chromium } from 'playwright'
import { mkdtemp, rm } from 'node:fs/promises'
import { tmpdir } from 'node:os'
import { join } from 'node:path'

const fixture = JSON.parse(process.env.EDUCORE_BROWSER_FIXTURE || '{}')
if (!fixture.email || !fixture.password || !fixture.attemptId) throw new Error('Browser fixture is missing')
const browserPath = process.env.EDUCORE_BROWSER_PATH || 'C:\\Program Files (x86)\\Microsoft\\Edge\\Application\\msedge.exe'
const profile = await mkdtemp(join(tmpdir(), 'educore-offline-quota-'))
const offlineAnswer = `offline-60-seconds-${Date.now()}`
let context

try {
  context = await chromium.launchPersistentContext(profile, { executablePath: browserPath, headless: true, serviceWorkers: 'allow' })
  const page = context.pages()[0] || await context.newPage()
  await page.goto('http://127.0.0.1:5174/')
  await page.evaluate(() => navigator.serviceWorker.ready)
  await page.reload()
  await page.waitForFunction(() => !!navigator.serviceWorker.controller)
  await page.getByRole('textbox', { name: 'Trường' }).fill(fixture.tenant)
  await page.getByRole('textbox', { name: 'Email' }).fill(fixture.email)
  await page.getByRole('textbox', { name: 'Mật khẩu' }).fill(fixture.password)
  await page.getByRole('button', { name: 'Đăng nhập', exact: true }).click()
  await page.getByRole('heading', { name: 'Bài thi của tôi' }).waitFor()
  await page.getByRole('textbox', { name: 'Mã lượt thi' }).fill(fixture.attemptId)
  await page.getByRole('button', { name: 'Mở bài thi' }).click()
  const answer = page.locator('textarea').first()
  await answer.waitFor()
  await answer.fill('online answer')
  await context.setOffline(true)
  await answer.fill(offlineAnswer)
  await page.waitForFunction(value => Object.values(localStorage).some(raw => raw.includes(value)), offlineAnswer)
  const offlineStarted = Date.now()
  await page.waitForTimeout(60_000)
  await page.reload({ waitUntil: 'domcontentloaded' })
  await answer.waitFor()
  if (await answer.inputValue() !== offlineAnswer) throw new Error('Offline answer did not survive 60 seconds and reload')

  const quotaExceeded = await page.evaluate(() => {
    let index = 0
    try {
      while (index < 100) localStorage.setItem(`qa:quota:${index++}`, 'x'.repeat(128 * 1024))
      return false
    } catch (error) { return error instanceof DOMException && error.name === 'QuotaExceededError' }
  })
  if (!quotaExceeded) throw new Error('Browser quota was not reached')
  await page.evaluate(() => {
    const original = Storage.prototype.setItem
    Storage.prototype.setItem = function (key, value) {
      if (key.startsWith('educore:exam:')) throw new DOMException('Quota exceeded', 'QuotaExceededError')
      return original.call(this, key, value)
    }
  })
  await answer.fill('answer that cannot be saved')
  await page.getByRole('alert').getByText(/Không thể lưu bản nháp trên thiết bị/).waitFor()
  if (await answer.inputValue() !== offlineAnswer) throw new Error('UI claimed an unsaved answer')
  await page.evaluate(() => {
    for (const key of Object.keys(localStorage)) if (key.startsWith('qa:quota:')) localStorage.removeItem(key)
  })
  await page.reload({ waitUntil: 'domcontentloaded' })
  await answer.waitFor()
  if (await answer.inputValue() !== offlineAnswer) throw new Error('Durable draft was lost after quota error')
  await context.setOffline(false)
  await page.waitForFunction(() => navigator.onLine)
  await page.getByText(/Đã đồng bộ câu trả lời lên máy chủ/).waitFor({ timeout: 20000 })
  await page.getByRole('button', { name: 'Nộp bài' }).click()
  await page.getByText(/Mã biên nhận:/).waitFor({ timeout: 20000 })
  const receiptText = await page.getByText(/Mã biên nhận:/).textContent()
  const receiptId = receiptText?.match(/[0-9a-f]{8}-[0-9a-f-]{27,}/i)?.[0]
  if (!receiptId) throw new Error('No receipt after reconnection')
  console.log(JSON.stringify({ offlineSeconds: Math.floor((Date.now() - offlineStarted) / 1000),
    offlineReload: true, draftRestored: true, quotaExceeded, quotaErrorVisible: true,
    receiptId, attemptId: fixture.attemptId }))
} finally {
  if (context) await context.close()
  if (!profile.startsWith(tmpdir())) throw new Error('Unsafe browser profile cleanup path')
  await rm(profile, { recursive: true, force: true })
}
