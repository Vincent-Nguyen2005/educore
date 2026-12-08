// Browser flow (P1): admin creates an exam in the UI -> publishes -> student takes it -> worker grades -> gradebook.
import { chromium } from 'playwright'

const { EDUCORE_ADMIN_EMAIL: adminEmail, EDUCORE_ADMIN_PASSWORD: adminPassword, EDUCORE_STUDENT_PASSWORD: studentPassword } = process.env
if (!adminEmail || !adminPassword || !studentPassword) throw new Error('Test credentials are missing')
const shots = process.env.EDUCORE_SCREENSHOT_DIR
const browserPath = process.env.EDUCORE_BROWSER_PATH || 'C:\\Program Files (x86)\\Microsoft\\Edge\\Application\\msedge.exe'
const web = 'http://127.0.0.1:5174/'
const api = 'http://127.0.0.1:8082'
const browser = await chromium.launch({ executablePath: browserPath, headless: true })
const shot = async (page, name) => { if (shots) await page.screenshot({ path: `${shots}/${name}.png`, fullPage: true }) }
async function login(page, tenant, email, password) {
  await page.goto(web)
  await page.getByRole('textbox', { name: 'Trường' }).fill(tenant)
  await page.getByRole('textbox', { name: 'Email' }).fill(email)
  await page.getByRole('textbox', { name: 'Mật khẩu' }).fill(password)
  await page.getByRole('button', { name: 'Đăng nhập', exact: true }).click()
}
try {
  const title = `Kiểm tra trình duyệt ${Date.now().toString(36)}`
  const admin = await (await browser.newContext({ viewport: { width: 1360, height: 900 } })).newPage()
  await login(admin, 'a', adminEmail, adminPassword)
  await admin.getByText('Dữ liệu trực tiếp từ PostgreSQL').waitFor()
  await admin.getByText('Sinh viên nguy cơ').waitFor()
  await admin.getByRole('button', { name: 'Lớp học phần', exact: true }).click()
  await admin.getByRole('button', { name: 'Chi tiết' }).first().click()
  await admin.getByRole('button', { name: 'Tài liệu & video' }).click()
  await admin.locator('table').nth(1).waitFor()
  await shot(admin, '09-lop-hoc-phan')
  await admin.getByRole('button', { name: 'Bài thi', exact: true }).click()
  const form = admin.getByRole('form', { name: 'Tạo bài thi' })
  await form.getByLabel('Tên bài thi').fill(title)
  const classOption = await form.getByLabel('Lớp').locator('option', { hasText: 'INT2204' }).first().getAttribute('value')
  await form.getByLabel('Lớp').selectOption(classOption)
  await form.getByRole('button', { name: 'Tạo bài thi' }).click()
  const qForm = admin.getByRole('form', { name: 'Thêm câu hỏi' })
  await qForm.waitFor()
  await qForm.getByLabel('Câu hỏi').fill('Từ khóa nào dùng để kế thừa lớp trong Java?')
  await qForm.getByLabel('Phương án A').fill('implements')
  await qForm.getByLabel('Phương án B').fill('extends')
  await qForm.getByLabel('Phương án C').fill('super')
  await qForm.getByLabel('Đúng').nth(1).check()
  await qForm.getByRole('button', { name: 'Thêm câu hỏi' }).click()
  await admin.getByText('đáp án B').waitFor()
  await admin.getByRole('button', { name: 'Xuất bản bài thi' }).click()
  await admin.locator('.badge.ok', { hasText: 'Đã xuất bản' }).first().waitFor()
  await shot(admin, '10-bai-thi')
  const loginResponse = await admin.request.post(`${api}/api/auth/login`, { headers: { 'X-Tenant-Slug': 'a' }, data: { email: adminEmail, password: adminPassword } })
  const token = (await loginResponse.json()).access_token
  const exams = await (await admin.request.get(`${api}/api/exams/`, { headers: { 'X-Tenant-Slug': 'a', Authorization: `Bearer ${token}` } })).json()
  const examId = exams.find(e => e.title === title).id

  const student = await (await browser.newContext({ viewport: { width: 1200, height: 900 } })).newPage()
  await login(student, 'a', 'sv02@a.edu.vn', studentPassword)
  const row = student.locator('[data-testid="my-exams"] tr', { hasText: title })
  await row.getByRole('button', { name: 'Làm bài' }).click()
  await student.locator('[data-testid="mcq"] input[value="B"]').check()
  await shot(student, '11-sinh-vien-lam-bai')
  await student.getByRole('button', { name: 'Nộp bài' }).click()
  await student.getByText('Mã biên nhận:').waitFor({ timeout: 20000 })
  await student.getByRole('button', { name: '← Danh sách bài thi' }).click()
  await student.locator('[data-testid="my-exams"] tr', { hasText: title }).getByText('1/1').waitFor({ timeout: 20000 })
  await student.getByRole('tab', { name: 'Bài tập' }).click()
  await student.locator('[data-testid="assignment"]').first().waitFor()
  await shot(student, '14-sinh-vien-bai-tap')

  await admin.getByRole('button', { name: 'Bảng điểm', exact: true }).click()
  await admin.getByLabel('Lớp').selectOption(classOption)
  const cell = admin.locator('[data-testid="gradebook"] tr', { hasText: '21020002' }).locator(`td[data-exam="${examId}"]`)
  await cell.filter({ hasText: '10' }).waitFor({ timeout: 15000 })
  const formula = await admin.getByTestId('formula-version').textContent()
  const cellText = (await cell.textContent()).trim()
  await shot(admin, '12-bang-diem')
  await admin.getByRole('button', { name: 'Cảnh báo', exact: true }).click()
  await admin.waitForFunction(() => Number(document.querySelector('[data-testid="risk-count"]')?.textContent || 0) > 0, null, { timeout: 10000 })
  const riskCount = Number(await admin.getByTestId('risk-count').textContent())
  await shot(admin, '13-canh-bao')
  if (riskCount < 1) throw new Error('Risk page is empty')
  console.log(JSON.stringify({ examCreatedInUi: title, published: true, studentSubmitted: 'sv02@a.edu.vn', autoGraded: '1/1', gradebookCell: cellText, formula: formula.trim(), riskStudents: riskCount }))
} finally { await browser.close() }
