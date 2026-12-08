import { FormEvent, useCallback, useEffect, useState } from 'react'
import qrcode from 'qrcode-generator'
import { apiFetch, type AuthSession } from './http'

type OpenedSession = { sessionId: string; token: string; qr: string; expiresAt: string }
type SessionStatus = { present: number; enrolled: number; expiresAt: string }

async function call<T>(session: AuthSession, path: string, init: RequestInit = {}): Promise<T> {
  const response = await apiFetch(session, path, init)
  const body = response.headers.get('Content-Type')?.includes('json') ? await response.json() : null
  if (!response.ok) throw new Error(body?.error ?? `Yêu cầu thất bại (HTTP ${response.status}).`)
  return body as T
}

function QrImage({ text }: { text: string }) {
  const qr = qrcode(0, 'M')
  qr.addData(text)
  qr.make()
  // The SVG is generated locally from the signed token; it contains no user-supplied markup.
  return <div className="qr-image" data-testid="attendance-qr" dangerouslySetInnerHTML={{ __html: qr.createSvgTag({ cellSize: 5, margin: 2, scalable: true }) }} />
}

/** Lecturer view: opens a 60-second QR session through the attendance plugin and shows live check-ins. */
export function LecturerAttendance({ session, classId }: { session: AuthSession; classId: string }) {
  const [opened, setOpened] = useState<OpenedSession | null>(null)
  const [status, setStatus] = useState<SessionStatus | null>(null)
  const [now, setNow] = useState(() => Date.now())
  const [error, setError] = useState('')
  const [busy, setBusy] = useState(false)

  async function open() {
    setBusy(true); setError(''); setStatus(null)
    try { setOpened(await call<OpenedSession>(session, '/attendance/sessions', { method: 'POST', body: JSON.stringify({ classId }) })) }
    catch (e) { setError((e as Error).message) } finally { setBusy(false) }
  }

  const poll = useCallback(async () => {
    if (!opened) return
    try { setStatus(await call<SessionStatus>(session, `/attendance/sessions/${opened.sessionId}`)) } catch { /* next tick retries */ }
  }, [session, opened])

  useEffect(() => {
    if (!opened) return
    void poll()
    const timer = window.setInterval(() => { setNow(Date.now()); void poll() }, 2000)
    return () => window.clearInterval(timer)
  }, [opened, poll])

  const remaining = opened ? Math.max(0, Math.round((Date.parse(opened.expiresAt) - now) / 1000)) : 0
  return <div className="attendance">
    <p className="muted">Mã QR do plugin <code>attendance-qr</code> (tiến trình riêng) ký bằng khoá HMAC của trường, hết hạn sau 60 giây.</p>
    <button className="primary" disabled={busy} onClick={open}>{opened && remaining > 0 ? 'Mở phiên mới' : 'Mở phiên điểm danh (60 giây)'}</button>
    {error && <p className="message error" role="alert">{error}</p>}
    {opened && <div className="attendance-live">
      {remaining > 0 ? <QrImage text={opened.qr} /> : <p className="message">Phiên đã hết hạn.</p>}
      <div>
        <p><strong data-testid="attendance-countdown">{remaining > 0 ? `Còn ${remaining} giây` : 'Hết hạn'}</strong></p>
        <p data-testid="attendance-present">Đã điểm danh: {status?.present ?? 0}/{status?.enrolled ?? '…'}</p>
        <label>Mã (cho sinh viên không quét được)<textarea readOnly rows={3} value={opened.token} data-testid="attendance-token" /></label>
      </div>
    </div>}
  </div>
}

type MyAttendance = { id: string; classCode: string; openedAt: string; present: boolean }

/** Student view: paste the code from the QR (or the scanned text) to check in. */
export function StudentAttendance({ session }: { session: AuthSession }) {
  const [token, setToken] = useState('')
  const [message, setMessage] = useState<{ ok: boolean; text: string } | null>(null)
  const [history, setHistory] = useState<MyAttendance[]>([])
  const reload = useCallback(async () => { try { setHistory(await call<MyAttendance[]>(session, '/my/attendance')) } catch { /* shown empty */ } }, [session])
  useEffect(() => { void reload() }, [reload])

  async function checkIn(event: FormEvent) {
    event.preventDefault()
    setMessage(null)
    try {
      const result = await call<{ classCode: string }>(session, '/attendance/check-in', { method: 'POST', body: JSON.stringify({ token: token.trim().replace(/^educore-attendance:/, '') }) })
      setMessage({ ok: true, text: `Đã điểm danh lớp ${result.classCode}.` }); setToken(''); await reload()
    } catch (e) { setMessage({ ok: false, text: (e as Error).message }) }
  }

  return <section className="panel"><h2>Điểm danh QR</h2>
    <form onSubmit={checkIn} aria-label="Điểm danh">
      <label>Mã điểm danh (quét QR trên màn hình giảng viên hoặc dán mã)<textarea required rows={3} value={token} onChange={e => setToken(e.target.value)} data-testid="checkin-token" /></label>
      <button className="primary">Điểm danh</button>
    </form>
    {message && <p className={`message ${message.ok ? '' : 'error'}`} role="status" data-testid="checkin-result">{message.text}</p>}
    <div className="table-wrap"><table><thead><tr><th>Lớp</th><th>Buổi</th><th>Trạng thái</th></tr></thead>
      <tbody>{history.map(h => <tr key={h.id}><td>{h.classCode}</td><td>{new Date(h.openedAt).toLocaleString('vi-VN')}</td><td>{h.present ? 'Có mặt' : 'Vắng'}</td></tr>)}</tbody></table></div>
  </section>
}
