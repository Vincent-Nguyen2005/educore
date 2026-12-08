// Browser flow (P2): lecturer signs in through the school IdP (OIDC) -> opens a QR attendance session served by the
// attendance plugin -> a student checks in with the code -> live count updates. Plus formula + plugin screens.
import { chromium } from 'playwright'

const { EDUCORE_ADMIN_EMAIL: adminEmail, EDUCORE_ADMIN_PASSWORD: adminPassword, EDUCORE_STUDENT_PASSWORD: studentPassword } = process.env
if (!adminEmail || !adminPassword || !studentPassword) throw new Error('Test credentials are missing')
const shots = process.env.EDUCORE_SCREENSHOT_DIR
const browserPath = process.env.EDUCORE_BROWSER_PATH || 'C:\\Program Files (x86)\\Microsoft\\Edge\\Application\\msedge.exe'
const web = 'http://127.0.0.1:5174/'
const browser = await chromium.launch({ executablePath: browserPath, headless: true })
const shot = async (page, name) => { if (shots) await page.screenshot({ path: `${shots}/${name}.png`, fullPage: true }) }
async function login(page, tenant, email, password) {
  await page.goto(web)
  await page.getByRole('textbox', { name: 'Trường' }).fill(tenant)
  await page.getByRole('textbox', { name: 'Email' }).fill(email)
  await page.getByRole('textbox', { name: 'Mật khẩu' }).fill(password)
  await page.getByRole('button', { name: 'Đăng nhập', exact: true }).click()
}
const result = {}
try {
  // Admin: expression formula + plugin registry with manifest data.
  const admin = await (await browser.newContext({ viewport: { width: 1360, height: 900 } })).newPage()
  await login(admin, 'a', adminEmail, adminPassword)
  await admin.getByText('Dữ liệu trực tiếp từ PostgreSQL').waitFor()
  await admin.getByRole('button', { name: 'Công thức điểm', exact: true }).click()
  await admin.locator('[data-testid="formula-expression"]').waitFor()
  result.formulaA = await admin.locator('[data-testid="formula-expression"]').inputValue()
  await shot(admin, '15-cong-thuc-bieu-thuc')
  await admin.getByRole('button', { name: 'Plugin', exact: true }).click()
  await admin.getByRole('cell', { name: 'attendance-qr' }).waitFor()
  result.pluginRow = (await admin.locator('tr', { hasText: 'attendance-qr' }).innerText()).replace(/\s+/g, ' ')
  await shot(admin, '16-plugin-manifest')

  // Lecturer: SSO through the mock IdP of school A.
  const lecturer = await (await browser.newContext({ viewport: { width: 1360, height: 900 } })).newPage()
  await lecturer.goto(web)
  await lecturer.getByRole('textbox', { name: 'Trường' }).fill('a')
  await shot(lecturer, '17-dang-nhap-sso')
  await lecturer.getByRole('button', { name: 'Đăng nhập bằng tài khoản trường' }).click()
  await lecturer.waitForURL(/127\.0\.0\.1:5175\/a\/authorize/)
  result.idpPage = lecturer.url().split('?')[0]
  await shot(lecturer, '18-idp-truong-a')
  await lecturer.getByRole('button', { name: 'gv.hung@a.edu.vn' }).click()
  await lecturer.waitForURL(web)
  await lecturer.getByRole('button', { name: 'Chi tiết' }).first().click()
  await lecturer.getByRole('button', { name: 'Điểm danh QR' }).click()
  await lecturer.getByRole('button', { name: 'Mở phiên điểm danh (60 giây)' }).click()
  await lecturer.locator('[data-testid="attendance-qr"] svg').waitFor()
  const token = await lecturer.locator('[data-testid="attendance-token"]').inputValue()
  await shot(lecturer, '19-giang-vien-qr')

  // Student: check in with the code.
  const student = await (await browser.newContext({ viewport: { width: 1200, height: 900 } })).newPage()
  await login(student, 'a', 'sv03@a.edu.vn', studentPassword)
  await student.getByRole('tab', { name: 'Điểm danh' }).click()
  await student.locator('[data-testid="checkin-token"]').fill(token)
  await student.getByRole('button', { name: 'Điểm danh', exact: true }).click()
  await student.locator('[data-testid="checkin-result"]', { hasText: 'Đã điểm danh' }).waitFor()
  result.checkIn = await student.locator('[data-testid="checkin-result"]').innerText()
  await shot(student, '20-sinh-vien-diem-danh')

  await lecturer.waitForFunction(() => /Đã điểm danh: [1-9]/.test(document.querySelector('[data-testid="attendance-present"]')?.textContent ?? ''), null, { timeout: 10000 })
  result.liveCount = await lecturer.locator('[data-testid="attendance-present"]').innerText()
  await shot(lecturer, '21-giang-vien-so-co-mat')

  // Cross-tenant: an IdP-A login attempt for school B ends on B's own IdP (separate issuer/client).
  const other = await (await browser.newContext()).newPage()
  await other.goto(web)
  await other.getByRole('textbox', { name: 'Trường' }).fill('b')
  await other.getByRole('button', { name: 'Đăng nhập bằng tài khoản trường' }).click()
  await other.waitForURL(/127\.0\.0\.1:5175\/b\/authorize/)
  result.idpB = other.url().split('?')[0]
  console.log(JSON.stringify(result))
  console.log('PASS: P2 browser flow (SSO -> QR session -> student check-in -> live count)')
} finally { await browser.close() }
