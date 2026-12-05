import { FormEvent, useCallback, useEffect, useState } from 'react'
import { apiFetch, apiJson, type AuthSession } from './http'

type Formula = { version: number; attendanceWeight: number; midtermWeight: number; finalWeight: number; published: boolean; createdAt: string }
const SAMPLE = { attendance: 8, midterm: 7, final: 9 }

export function GradingPanel({ session }: { session: AuthSession }) {
  const [formulas, setFormulas] = useState<Formula[]>([])
  const [weights, setWeights] = useState({ attendanceWeight: 20, midtermWeight: 30, finalWeight: 50 })
  const [preview, setPreview] = useState<{ version: number; total: number } | null>(null)
  const [error, setError] = useState('')
  const [busy, setBusy] = useState(false)

  const reload = useCallback(async () => {
    const list = await apiJson<Formula[]>(session, '/grading/formulas')
    setFormulas(list)
    const current = list.find(x => x.published)
    if (current) setWeights({ attendanceWeight: current.attendanceWeight, midtermWeight: current.midtermWeight, finalWeight: current.finalWeight })
  }, [session])
  useEffect(() => { reload().catch((e: Error) => setError(e.message)) }, [reload])

  async function run(action: () => Promise<unknown>) {
    setBusy(true); setError('')
    try { await action(); await reload(); setPreview(null) } catch (e) { setError((e as Error).message) } finally { setBusy(false) }
  }

  async function saveVersion(event: FormEvent) {
    event.preventDefault()
    await run(async () => {
      const created = await apiJson<Formula>(session, '/grading/formulas', { method: 'POST', body: JSON.stringify(weights) })
      await apiJson(session, `/grading/formulas/${created.version}/publish`, { method: 'POST' })
    })
  }

  async function tryScore() {
    setBusy(true); setError('')
    try { setPreview(await apiJson(session, '/grading/preview', { method: 'POST', body: JSON.stringify(SAMPLE) })) }
    catch (e) { setError((e as Error).message) } finally { setBusy(false) }
  }

  const current = formulas.find(x => x.published)
  const sum = weights.attendanceWeight + weights.midtermWeight + weights.finalWeight
  return <div className="stack">
    <section className="panel"><h2>Công thức điểm hiện hành {current && <span className="count">v{current.version}</span>}</h2>
      {error && <p className="message error" role="alert">{error}</p>}
      <form className="inline-form" onSubmit={saveVersion}>
        {([['attendanceWeight', 'Chuyên cần (%)'], ['midtermWeight', 'Giữa kỳ (%)'], ['finalWeight', 'Cuối kỳ (%)']] as const).map(([key, label]) =>
          <label key={key}>{label}<input type="number" min={0} max={100} step={0.01} required value={weights[key]}
            onChange={e => setWeights({ ...weights, [key]: Number(e.target.value) })} /></label>)}
        <button className="primary" disabled={busy || sum !== 100}>Lưu thành version mới và áp dụng</button>
      </form>
      {sum !== 100 && <p className="message error">Tổng trọng số phải bằng 100 (hiện {sum}).</p>}
      <div className="try-score">
        <button className="secondary" disabled={busy || !current} onClick={tryScore}>Tính thử</button>
        <span className="muted">Bộ điểm mẫu chung: chuyên cần {SAMPLE.attendance}, giữa kỳ {SAMPLE.midterm}, cuối kỳ {SAMPLE.final}</span>
        {preview && <strong className="score" data-testid="preview-total">Điểm tổng = {preview.total.toLocaleString('vi-VN')} (v{preview.version})</strong>}
      </div>
    </section>
    <section className="panel"><h2>Lịch sử version</h2>
      <div className="table-wrap"><table><thead><tr><th>Version</th><th>Chuyên cần</th><th>Giữa kỳ</th><th>Cuối kỳ</th><th>Trạng thái</th><th>Thao tác</th></tr></thead>
        <tbody>{[...formulas].reverse().map(f => <tr key={f.version}><td>v{f.version}</td><td>{f.attendanceWeight}</td><td>{f.midtermWeight}</td><td>{f.finalWeight}</td>
          <td>{f.published ? 'Đang áp dụng' : 'Lưu trữ'}</td>
          <td>{!f.published && <button className="text-button" disabled={busy} onClick={() => run(() => apiJson(session, `/grading/formulas/${f.version}/publish`, { method: 'POST' }))}>
            {current && f.version < current.version ? 'Rollback về version này' : 'Áp dụng'}</button>}</td></tr>)}</tbody></table>
        {formulas.length === 0 && <p className="empty">Chưa có công thức.</p>}</div>
    </section>
  </div>
}

type CatalogItem = { id: string; version: string; extensionPoint: string; permission: string }
type Installed = { pluginId: string; state: string; installedAt: string }

export function PluginPanel({ session }: { session: AuthSession }) {
  const [catalog, setCatalog] = useState<CatalogItem[]>([])
  const [installed, setInstalled] = useState<Installed[]>([])
  const [error, setError] = useState('')
  const [busy, setBusy] = useState(false)
  const reload = useCallback(async () => {
    const [c, i] = await Promise.all([apiJson<CatalogItem[]>(session, '/plugins/catalog'), apiJson<Installed[]>(session, '/plugins/')])
    setCatalog(c); setInstalled(i)
  }, [session])
  useEffect(() => { reload().catch((e: Error) => setError(e.message)) }, [reload])

  async function change(id: string, action: 'install' | 'enable' | 'disable' | 'uninstall') {
    setBusy(true); setError('')
    try {
      await apiJson(session, action === 'uninstall' ? `/plugins/${id}` : `/plugins/${id}/${action}`, { method: action === 'uninstall' ? 'DELETE' : 'POST' })
      await reload()
    } catch (e) { setError((e as Error).message) } finally { setBusy(false) }
  }

  return <section className="panel"><h2>Plugin của trường</h2>
    <p className="muted">Cài / bật / tắt / gỡ có hiệu lực ngay qua registry; core không cần deploy lại. Chỉ plugin đã được operator duyệt mới xuất hiện.</p>
    {error && <p className="message error" role="alert">{error}</p>}
    <div className="table-wrap"><table><thead><tr><th>Plugin</th><th>Version</th><th>Extension point</th><th>Quyền</th><th>Trạng thái</th><th>Thao tác</th></tr></thead>
      <tbody>{catalog.map(item => {
        const state = installed.find(x => x.pluginId === item.id)?.state ?? 'Chưa cài'
        const isInstalled = state !== 'Chưa cài' && state !== 'Uninstalled'
        return <tr key={item.id}><td>{item.id}</td><td>{item.version}</td><td><code>{item.extensionPoint}</code></td><td><code>{item.permission}</code></td>
          <td><strong className={`plugin-state state-${state.toLowerCase().replace(/\s+/g, '-')}`}>{pluginStates[state] ?? state}</strong></td><td>
            {!isInstalled && <button className="text-button" disabled={busy} onClick={() => change(item.id, 'install')}>Cài</button>}
            {isInstalled && state !== 'Enabled' && <button className="text-button" disabled={busy} onClick={() => change(item.id, 'enable')}>Bật</button>}
            {state === 'Enabled' && <button className="text-button" disabled={busy} onClick={() => change(item.id, 'disable')}>Tắt</button>}
            {isInstalled && <button className="text-button danger" disabled={busy} onClick={() => change(item.id, 'uninstall')}>Gỡ</button>}
          </td></tr>
      })}</tbody></table>
      {catalog.length === 0 && <p className="empty">Chưa có plugin nào được duyệt. Operator chạy: <code>scripts/plugin-approval.ps1 -Action Approve</code></p>}</div>
  </section>
}

const pluginStates: Record<string, string> = { Installed: 'Đã cài', Enabled: 'Đang bật', Disabled: 'Đã tắt', Uninstalled: 'Đã gỡ' }

const otherTenant = (slug: string) => slug === 'a' ? 'b' : 'a'

export function IsolationCheck({ session }: { session: AuthSession }) {
  const [result, setResult] = useState<{ status: number; target: string; at: Date } | null>(null)
  const [busy, setBusy] = useState(false)
  async function check() {
    setBusy(true)
    const target = otherTenant(session.tenant)
    try {
      const response = await apiFetch(session, '/admin/dashboard', {}, { tenantOverride: target, quiet401: true })
      setResult({ status: response.status, target, at: new Date() })
    } catch { setResult({ status: 0, target, at: new Date() }) } finally { setBusy(false) }
  }
  const pass = result?.status === 403
  return <section className="panel"><h2>Kiểm tra cách ly tenant</h2>
    <p className="muted">Gọi <code>GET /api/admin/dashboard</code> bằng token của trường {session.tenant.toUpperCase()} nhưng gửi header <code>X-Tenant-Slug: {otherTenant(session.tenant)}</code>. Mong đợi HTTP 403.</p>
    <div className="try-score"><button className="secondary" disabled={busy} onClick={check}>Kiểm tra cách ly</button>
      {result && <span className={`isolation-result ${pass ? 'pass' : 'fail'}`} data-testid="isolation-result">
        {pass ? 'ĐẠT' : 'FAIL'} · HTTP {result.status || 'lỗi mạng'} · token {session.tenant.toUpperCase()} → header {result.target.toUpperCase()} · {result.at.toLocaleTimeString('vi-VN')}</span>}</div>
  </section>
}
