import { chromium } from 'playwright'

const email = process.env.EDUCORE_ADMIN_EMAIL
const password = process.env.EDUCORE_ADMIN_PASSWORD
if (!email || !password) throw new Error('Admin test credentials are missing')
const browserPath = process.env.EDUCORE_BROWSER_PATH || 'C:\\Program Files (x86)\\Microsoft\\Edge\\Application\\msedge.exe'
const browser = await chromium.launch({ executablePath: browserPath, headless: true })
let studentId
let token
const base = 'http://127.0.0.1:8082'
try {
  const page = await browser.newPage()
  const login = await page.request.post(`${base}/api/auth/login`, {
    headers: { 'X-Tenant-Slug': 'a' }, data: { email, password },
  })
  if (!login.ok()) throw new Error(`Admin API login failed: ${login.status()}`)
  token = (await login.json()).access_token
  await page.goto('http://127.0.0.1:5174/')
  await page.getByRole('textbox', { name: 'Trường' }).fill('a')
  await page.getByRole('textbox', { name: 'Email' }).fill(email)
  await page.getByRole('textbox', { name: 'Mật khẩu' }).fill(password)
  await page.getByRole('button', { name: 'Đăng nhập' }).click()
  await page.getByText('Dữ liệu trực tiếp từ PostgreSQL').waitFor()
  await page.getByRole('heading', { name: 'Mục tiêu: 8.000 lượt nộp trong 5 giây' }).waitFor()
  await page.locator('.load-bars progress').first().waitFor()
  const demoText = await page.locator('.load-demo').textContent()
  if (!demoText.includes('Lần chạy:') || !demoText.includes('HTTP 202 được xác nhận')) {
    throw new Error('Measured load demo is missing from admin page')
  }
  const demoResponse = await page.request.get(`${base}/api/admin/load-demo`, {
    headers: { 'X-Tenant-Slug': 'a', Authorization: `Bearer ${token}` },
  })
  if (!demoResponse.ok()) throw new Error(`Admin load demo API failed: ${demoResponse.status()}`)
  const demo = await demoResponse.json()
  if (demo.tenant !== 'a' || !demo.run || !demoText.includes(demo.run)) throw new Error('Admin page does not show the measured tenant run')
  const crossTenantDemo = await page.request.get(`${base}/api/admin/load-demo`, {
    headers: { 'X-Tenant-Slug': 'b', Authorization: `Bearer ${token}` },
  })
  if (crossTenantDemo.status() !== 403) throw new Error(`Cross-tenant load demo was not blocked: ${crossTenantDemo.status()}`)
  const anonymousDemo = await page.request.get(`${base}/api/admin/load-demo`, { headers: { 'X-Tenant-Slug': 'a' } })
  if (anonymousDemo.status() !== 401) throw new Error(`Anonymous load demo was not blocked: ${anonymousDemo.status()}`)
  const count = page.locator('.live-stats article').first().locator('strong')
  await count.waitFor()
  const before = Number((await count.textContent()).replace(/[^0-9]/g, ''))
  const created = await page.request.post(`${base}/api/students/`, {
    headers: { 'X-Tenant-Slug': 'a', Authorization: `Bearer ${token}` },
    data: { studentNumber: `LIVE-${crypto.randomUUID().slice(0, 12)}`, fullName: 'Dashboard polling check' },
  })
  if (created.status() !== 201) throw new Error(`Student create failed: ${created.status()}`)
  studentId = (await created.json()).id
  await page.waitForFunction(target => {
    const value = document.querySelector('.live-stats article strong')?.textContent || ''
    return Number(value.replace(/[^0-9]/g, '')) === target
  }, before + 1, { timeout: 12000 })
  if (process.env.EDUCORE_DASHBOARD_SCREENSHOT) {
    await page.screenshot({ path: process.env.EDUCORE_DASHBOARD_SCREENSHOT, fullPage: true })
  }
  if (process.env.EDUCORE_DASHBOARD_PANEL_SCREENSHOT) {
    await page.locator('.load-demo').screenshot({ path: process.env.EDUCORE_DASHBOARD_PANEL_SCREENSHOT })
  }
  console.log(JSON.stringify({ adminPage: true, autoRefresh: true, before, after: before + 1, tenant: 'a', loadRun: demo.run, loadCount: demo.count, crossTenant: 403, anonymous: 401 }))
} finally {
  try {
    if (studentId && token) {
      const response = await fetch(`${base}/api/students/${studentId}`, {
        method: 'DELETE', headers: { 'X-Tenant-Slug': 'a', Authorization: `Bearer ${token}` },
      })
      if (response.status !== 204) throw new Error('Dashboard test student cleanup failed')
    }
  } finally { await browser.close() }
}
