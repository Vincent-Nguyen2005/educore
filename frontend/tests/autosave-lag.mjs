// P3 client autosave: the student keeps answering (a new value every second for 30 s). Every answer must be stored
// locally at once, and the server copy must never lag more than 15 s behind (fixed 5 s sync tick, not reset by typing).
import { chromium } from 'playwright'

const fixture = JSON.parse(process.env.EDUCORE_BROWSER_FIXTURE || '{}')
if (!fixture.email || !fixture.password || !fixture.attemptId) throw new Error('Browser fixture is missing')
const browserPath = process.env.EDUCORE_BROWSER_PATH || 'C:\\Program Files (x86)\\Microsoft\\Edge\\Application\\msedge.exe'
const web = 'http://127.0.0.1:5174/'
const api = 'http://127.0.0.1:8082'
const browser = await chromium.launch({ executablePath: browserPath, headless: true })
try {
  const context = await browser.newContext()
  const page = await context.newPage()
  await page.goto(web)
  await page.getByRole('textbox', { name: 'Trường' }).fill(fixture.tenant)
  await page.getByRole('textbox', { name: 'Email' }).fill(fixture.email)
  await page.getByRole('textbox', { name: 'Mật khẩu' }).fill(fixture.password)
  await page.getByRole('button', { name: 'Đăng nhập', exact: true }).click()
  await page.locator('[data-testid="my-exams"] tr', { hasText: 'Browser test' }).getByRole('button', { name: 'Làm bài' }).click()
  const box = page.locator('textarea').first()
  await box.waitFor()
  const token = (await (await context.request.post(`${api}/api/auth/login`, { headers: { 'X-Tenant-Slug': fixture.tenant }, data: { email: fixture.email, password: fixture.password } })).json()).access_token
  const serverValue = async () => {
    const r = await context.request.get(`${api}/api/exam-attempts/${fixture.attemptId}`, { headers: { 'X-Tenant-Slug': fixture.tenant, Authorization: `Bearer ${token}` } })
    const answers = JSON.parse((await r.json()).attempt.answersJson || '{}')
    return answers[fixture.questionId] ?? ''
  }
  const typedAt = new Map()
  let localMisses = 0
  let maxLag = 0
  let lastServer = ''
  const started = Date.now()
  for (let i = 1; i <= 30; i++) {
    const value = `answer-${i}`
    await box.fill(value)
    typedAt.set(value, Date.now())
    const local = await page.evaluate(v => Object.values(localStorage).some(raw => raw.includes(v)), value)
    if (!local) localMisses++
    lastServer = await serverValue()
    // Lag = age of the newest answer the server has not received yet (time since the first answer newer than the server copy).
    const serverIndex = lastServer ? Number(lastServer.split('-')[1]) : 0
    const firstUnsynced = typedAt.get(`answer-${serverIndex + 1}`)
    if (firstUnsynced) maxLag = Math.max(maxLag, (Date.now() - firstUnsynced) / 1000)
    await page.waitForTimeout(Math.max(0, started + i * 1000 - Date.now()))
  }
  // After the student stops, the final answer reaches the server within one tick.
  const stoppedAt = Date.now()
  while (lastServer !== 'answer-30' && Date.now() - stoppedAt < 15000) { await page.waitForTimeout(250); lastServer = await serverValue() }
  const finalSyncSeconds = (Date.now() - stoppedAt) / 1000
  const result = { answers: 30, localMisses, maxServerLagSeconds: Math.round(maxLag * 10) / 10, finalSyncSeconds: Math.round(finalSyncSeconds * 10) / 10, finalServerValue: lastServer }
  console.log(JSON.stringify(result))
  if (localMisses !== 0 || maxLag > 15 || lastServer !== 'answer-30') throw new Error('Autosave criteria not met')
  console.log('PASS: every answer saved locally; server lag <= 15 s while answering continuously')
} finally { await browser.close() }
