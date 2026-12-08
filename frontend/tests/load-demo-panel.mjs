// QA-01 panel check: the admin of school A keeps the dashboard open (via net-web), an 8,000/5 s run for tenant A is
// started through the load balancer (several API replicas), and the panel must show that run's id and its ADR-009
// label within 5 s of the run's final result being written. The panel reads the run from PostgreSQL
// (load_test_runs, FORCE RLS), so it does not matter which replica serves the page or wrote nothing at all.
import { chromium } from 'playwright'
import { spawn } from 'node:child_process'
import { readdirSync, readFileSync, statSync } from 'node:fs'
import path from 'node:path'

const email = process.env.EDUCORE_ADMIN_EMAIL
const password = process.env.EDUCORE_ADMIN_PASSWORD
if (!email || !password) throw new Error('Admin test credentials are missing')
const count = Number(process.env.EDUCORE_PANEL_COUNT || 8000)
const seconds = Number(process.env.EDUCORE_PANEL_SECONDS || 5)
const root = path.resolve(import.meta.dirname, '..', '..')
const results = path.join(root, 'results')
const browserPath = process.env.EDUCORE_BROWSER_PATH || 'C:\\Program Files (x86)\\Microsoft\\Edge\\Application\\msedge.exe'
const browser = await chromium.launch({ executablePath: browserPath, headless: true })
try {
  const page = await browser.newPage()
  await page.goto('http://127.0.0.1:5174/')
  await page.getByRole('textbox', { name: 'Trường' }).fill('a')
  await page.getByRole('textbox', { name: 'Email' }).fill(email)
  await page.getByRole('textbox', { name: 'Mật khẩu' }).fill(password)
  await page.getByRole('button', { name: 'Đăng nhập', exact: true }).click()
  await page.getByRole('heading', { name: 'Mục tiêu: 8.000 lượt nộp trong 5 giây' }).waitFor()
  const before = await page.locator('.load-demo').innerText()

  const startedAt = Date.now()
  const runner = spawn('powershell', ['-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', path.join(root, 'tests', 'run-load-dotnet.ps1'),
    '-Count', String(count), '-Seconds', String(seconds), '-Tenant', 'a', '-NoBuild'], { cwd: root, stdio: ['ignore', 'pipe', 'pipe'] })
  let output = ''
  runner.stdout.on('data', d => { output += d })
  runner.stderr.on('data', d => { output += d })
  // Watch the panel for the whole run (every 100 ms): note when it first shows the run as running, and the first time
  // it shows a final label (Đạt (ADR-009) / Chưa đạt) for a run id that is not the one shown before the run.
  let sawRunning = false
  let finalSeen = null
  let done = false
  let doneAt = Infinity
  const exitPromise = new Promise(resolve => runner.on('exit', code => { done = true; resolve(code) }))
  const watcher = (async () => {
    while (!finalSeen) {
      const state = await page.evaluate(() => {
        const panel = document.querySelector('.load-demo')
        return { text: panel?.innerText ?? '', badge: panel?.querySelector('.load-badge')?.textContent ?? '' }
      }).catch(() => null)
      if (state) {
        if (state.badge === 'Đang chạy') sawRunning = true
        const run = state.text.match(/Mã (\w{12})/)?.[1]
        if ((state.badge.startsWith('Đạt (ADR-009)') || state.badge === 'Chưa đạt') && run && !before.includes(run))
          finalSeen = { at: Date.now(), run, badge: state.badge }
      }
      if (done && !finalSeen && Date.now() - doneAt > 15000) return
      await new Promise(r => setTimeout(r, 100))
    }
  })()
  const exitCode = await exitPromise
  doneAt = Date.now()
  await watcher
  if (exitCode !== 0) throw new Error(`load run failed (${exitCode}):
${output.slice(-2000)}`)

  const file = readdirSync(results).filter(f => f.startsWith(`qa01-dotnet-${count}-${seconds}-`))
    .map(f => ({ f, t: statSync(path.join(results, f)).mtimeMs })).filter(x => x.t >= startedAt).sort((a, b) => b.t - a.t)[0]
  if (!file) throw new Error('no result file for this run')
  const result = JSON.parse(readFileSync(path.join(results, file.f), 'utf8'))
  const size = count === 8000 && seconds === 5 ? '' : ` · lượt ${count.toLocaleString('vi-VN')}/${seconds} s`
  const expectedLabel = result.verdict.passed ? `Đạt (ADR-009)${size}` : 'Chưa đạt'
  if (!finalSeen) throw new Error('panel never showed a final label for the new run')
  if (finalSeen.run !== result.run) throw new Error(`panel showed run ${finalSeen.run}, expected ${result.run}`)
  if (finalSeen.badge !== expectedLabel) throw new Error(`panel label "${finalSeen.badge}", expected "${expectedLabel}"`)
  // The final DB write happens right after the result file is written; measure from the file's write time.
  const shownAfterMs = Math.round(finalSeen.at - file.t)
  const panel = await page.locator('.load-demo').innerText()
  const secondary = panel.match(/ACK trong cửa sổ 5 giây \(chỉ số phụ\)\s*([\d.]+)/)?.[1]
  if (process.env.EDUCORE_PANEL_SCREENSHOT) await page.locator('.load-demo').screenshot({ path: process.env.EDUCORE_PANEL_SCREENSHOT })
  const summary = {
    run: result.run, passed: result.verdict.passed, label: expectedLabel, apiInstances: result.apiInstances,
    requestsPerApiInstance: result.requestsPerApiInstance, p95Ms: result.p95Ms, acknowledged: result.acknowledged,
    secondaryAckWithin5s: result.acknowledgedWithinSchedule, secondaryShownOnPanel: secondary, sawRunningDuringRun: sawRunning,
    panelShownWithinMsAfterResult: shownAfterMs, panelBefore: before.split('\n').find(l => l.startsWith('Lần chạy')) ?? null,
  }
  console.log(JSON.stringify(summary))
  if (shownAfterMs > 5000) throw new Error(`panel showed the run after ${shownAfterMs} ms (> 5000)`)
  if (!secondary || Number(secondary.replace(/\./g, '')) !== result.acknowledgedWithinSchedule) throw new Error('secondary metric missing or wrong on the panel')
  if (!sawRunning) throw new Error('panel never showed the run as running')
  if (process.env.EDUCORE_PANEL_MIN_INSTANCES && result.apiInstances < Number(process.env.EDUCORE_PANEL_MIN_INSTANCES))
    throw new Error(`only ${result.apiInstances} API instance(s) answered`)
} finally { await browser.close() }
