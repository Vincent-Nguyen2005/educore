import { chromium } from 'playwright'
import { mkdtemp, rm } from 'node:fs/promises'
import { tmpdir } from 'node:os'
import { join } from 'node:path'

const fixture = JSON.parse(process.env.EDUCORE_BROWSER_FIXTURE || '{}')
if (!fixture.email || !fixture.password || !fixture.attemptId) throw new Error('Browser fixture is missing')
const browserPath = process.env.EDUCORE_BROWSER_PATH || 'C:\\Program Files (x86)\\Microsoft\\Edge\\Application\\msedge.exe'
const profile = await mkdtemp(join(tmpdir(), 'educore-qa02-'))
const url = 'http://127.0.0.1:5174/'
const answer = `offline-close-reopen-${Date.now()}`
let context
let offlineShellLoaded = false
let offlineExamVisible = false
let localDraftSurvived = false
let receiptId = null

async function login(page) {
  await page.getByRole('textbox', { name: 'Trường' }).fill(fixture.tenant)
  await page.getByRole('textbox', { name: 'Email' }).fill(fixture.email)
  await page.getByRole('textbox', { name: 'Mật khẩu' }).fill(fixture.password)
  await page.getByRole('button', { name: 'Đăng nhập', exact: true }).click()
  // First login shows the exam list; after a restart the in-progress attempt is reopened directly.
  await page.locator('[data-testid="my-exams"], textarea').first().waitFor()
}

try {
  context = await chromium.launchPersistentContext(profile, { executablePath: browserPath, headless: true, serviceWorkers: 'allow' })
  let page = context.pages()[0] || await context.newPage()
  await page.goto(url)
  await page.evaluate(() => navigator.serviceWorker.ready)
  await page.reload()
  await page.waitForFunction(() => !!navigator.serviceWorker.controller)
  await login(page)
  await page.locator('[data-testid="my-exams"] tr', { hasText: 'Browser test' }).getByRole('button', { name: 'Làm bài' }).click()
  await page.locator('textarea').first().waitFor()
  await page.locator('textarea').first().fill('online answer')
  await context.setOffline(true)
  await page.locator('textarea').first().fill(answer)
  await page.waitForFunction(value => Object.values(localStorage).some(raw => raw.includes(value)), answer)
  await context.close() // closes the entire persistent browser process
  context = null

  context = await chromium.launchPersistentContext(profile, { executablePath: browserPath, headless: true, serviceWorkers: 'allow' })
  await context.setOffline(true)
  page = context.pages()[0] || await context.newPage()
  await page.goto(url, { waitUntil: 'domcontentloaded' })
  offlineShellLoaded = await page.getByRole('heading', { name: /Chào mừng trở lại|Bài thi của tôi/ }).isVisible()
  offlineExamVisible = await page.getByRole('heading', { name: 'Bài thi của tôi' }).isVisible().catch(() => false)
  localDraftSurvived = await page.evaluate(value => Object.values(localStorage).some(raw => raw.includes(value)), answer)
  if (!offlineShellLoaded || !localDraftSurvived) throw new Error('Offline app shell or local draft did not survive browser restart')
  await context.setOffline(false)
  if (!offlineExamVisible) await login(page)
  await page.locator('textarea').first().waitFor()
  const restored = await page.locator('textarea').first().inputValue()
  if (restored !== answer) throw new Error('Offline answer was not restored after authentication')
  await page.getByRole('button', { name: 'Nộp bài' }).click()
  await page.getByText(/Mã biên nhận:/).waitFor({ timeout: 20000 })
  const receiptText = await page.getByText(/Mã biên nhận:/).textContent()
  receiptId = receiptText?.match(/[0-9a-f]{8}-[0-9a-f-]{27,}/i)?.[0] || null
  if (!receiptId) throw new Error('Submission receipt was not shown')
  console.log(JSON.stringify({ offlineShellLoaded, offlineExamVisible, localDraftSurvived,
    recoveredAfterLogin: restored === answer, receiptId, attemptId: fixture.attemptId }))
} finally {
  if (context) await context.close()
  if (!profile.startsWith(tmpdir())) throw new Error('Unsafe browser profile cleanup path')
  await rm(profile, { recursive: true, force: true })
}
