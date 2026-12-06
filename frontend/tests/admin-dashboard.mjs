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
  await page.getByRole('button', { name: 'Đăng nhập', exact: true }).click()
  await page.getByText('Dữ liệu trực tiếp từ PostgreSQL').waitFor()
  await page.getByRole('heading', { name: 'Mục tiêu: 8.000 lượt nộp trong 5 giây' }).waitFor()
  // Load runs now write to the isolated `loadtest` tenant; tenant a shows its own (normally empty) panel only.
  const demoResponse = await page.request.get(`${base}/api/admin/load-demo`, {
    headers: { 'X-Tenant-Slug': 'a', Authorization: `Bearer ${token}` },
  })
  if (!demoResponse.ok()) throw new Error(`Admin load demo API failed: ${demoResponse.status()}`)
  const demo = await demoResponse.json()
  if (demo.available !== false && demo.tenant !== 'a') throw new Error('Load demo panel leaked another tenant run')
  const crossTenantDemo = await page.request.get(`${base}/api/admin/load-demo`, {
    headers: { 'X-Tenant-Slug': 'b', Authorization: `Bearer ${token}` },
  })
  if (crossTenantDemo.status() !== 403) throw new Error(`Cross-tenant load demo was not blocked: ${crossTenantDemo.status()}`)
  const anonymousDemo = await page.request.get(`${base}/api/admin/load-demo`, { headers: { 'X-Tenant-Slug': 'a' } })
  if (anonymousDemo.status() !== 401) throw new Error(`Anonymous load demo was not blocked: ${anonymousDemo.status()}`)
  const count = page.locator('.live-stats article').first().locator('strong')
  await count.waitFor()
  const before = Number((await count.textContent()).replace(/[^0-9]/g, ''))
  const cardValues = Object.fromEntries(await page.locator('.live-stats article').evaluateAll(items =>
    items.map(item => [item.querySelector('p').textContent.trim(), Number(item.querySelector('strong').textContent.replace(/[^0-9]/g, ''))])))
  if (process.env.EDUCORE_EXPECT_SEED === '1') {
    const expected = { 'Sinh viên': 30, 'Giảng viên': 3, 'Học phần': 3, 'Lớp học phần': 2, 'Bài thi đang mở': 1, 'Lượt thi chưa nộp': 30 }
    for (const [label, value] of Object.entries(expected))
      if (cardValues[label] !== value) throw new Error(`Dashboard card ${label}=${cardValues[label]} does not match seed ${value}`)
  }
  const shots = process.env.EDUCORE_SCREENSHOT_DIR
  const shot = async name => { if (shots) await page.screenshot({ path: `${shots}/${name}.png`, fullPage: true }) }
  await shot('01-tong-quan')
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
  // Session header: who is logged in, role, tenant badge and token countdown.
  const header = page.getByRole('banner', { name: 'Tài khoản đang đăng nhập' })
  await header.getByText('Đang đăng nhập:').waitFor()
  await page.locator('.tenant-badge.tenant-a').waitFor()
  const headerText = await header.textContent()
  if (!headerText.includes(email.toLowerCase()) || !headerText.includes('Vai trò: TenantAdmin') || !headerText.includes('[A]') || !/Token còn \d\d:\d\d/.test(headerText))
    throw new Error(`Session header is incomplete: ${headerText}`)
  for (const [label, name] of [['Sinh viên', '02-sinh-vien'], ['Giảng viên', '03-giang-vien'], ['Học phần', '04-hoc-phan'], ['Học kỳ', '05-hoc-ky'], ['Plugin', '07-plugin']]) {
    await page.getByRole('button', { name: label, exact: true }).click()
    await page.locator('table').first().waitFor()
    await page.waitForTimeout(400)
    await shot(name)
  }
  await page.getByRole('button', { name: 'Tổng quan', exact: true }).click()
  // Isolation check button: token A + header B must be blocked.
  await page.getByRole('button', { name: 'Kiểm tra cách ly' }).click()
  await page.locator('[data-testid="isolation-result"].pass').waitFor()
  // Grading formula "Tính thử" with the shared sample must match QA-04 (A = 8,2).
  await page.getByRole('button', { name: 'Công thức điểm' }).click()
  await page.getByRole('button', { name: 'Tính thử', exact: true }).click()
  const total = await page.getByTestId('preview-total').textContent()
  if (!total.includes('8,2')) throw new Error(`Tenant A preview mismatch: ${total}`)
  await shot('06-cong-thuc-diem')
  // Audit page refreshes by itself and shows the student update made through the API.
  await page.getByRole('button', { name: 'Nhật ký thao tác' }).click()
  await page.locator('.audit-table').waitFor()
  const renamed = await page.request.put(`${base}/api/students/${studentId}`, {
    headers: { 'X-Tenant-Slug': 'a', Authorization: `Bearer ${token}` },
    data: { studentNumber: `LIVE-${studentId.slice(0, 8)}`, fullName: 'Dashboard polling check (audit)' },
  })
  const auditId = renamed.headers()['x-audit-id']
  if (renamed.status() !== 204 || !auditId) throw new Error(`Audited update failed: ${renamed.status()}`)
  const auditStart = Date.now()
  await page.locator('.audit-table tbody tr td:first-child', { hasText: new RegExp(`^${auditId}$`) }).waitFor({ timeout: 7000 })
  const auditSeconds = (Date.now() - auditStart) / 1000
  await page.locator('.audit-detail summary').first().click()
  await shot('08-nhat-ky')
  if (process.env.EDUCORE_DASHBOARD_SCREENSHOT) {
    await page.screenshot({ path: process.env.EDUCORE_DASHBOARD_SCREENSHOT, fullPage: true })
  }
  if (process.env.EDUCORE_DASHBOARD_PANEL_SCREENSHOT) {
    await page.locator('.load-demo').screenshot({ path: process.env.EDUCORE_DASHBOARD_PANEL_SCREENSHOT })
  }
  console.log(JSON.stringify({ adminPage: true, autoRefresh: true, before, after: before + 1, tenant: 'a', seedCards: cardValues, crossTenant: 403, anonymous: 401,
    sessionHeader: true, isolationButton: 'ĐẠT', gradingPreviewA: total.trim(), auditRowVisibleSeconds: auditSeconds, auditId }))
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
