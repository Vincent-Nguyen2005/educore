import { useEffect, useState } from 'react'
import { apiFetch, signalUnauthorized, type AuthSession } from './http'

export type Me = {
  userId: string; displayName: string; email: string; role: string
  tenantId: string; tenantCode: string; tenantName: string; tokenExpiresAt: string | null
}

function remaining(ms: number) {
  const total = Math.max(0, Math.floor(ms / 1000))
  return `${Math.floor(total / 60).toString().padStart(2, '0')}:${(total % 60).toString().padStart(2, '0')}`
}

export default function AdminHeader({ session, onLogout }: { session: AuthSession; onLogout: () => void }) {
  const [me, setMe] = useState<Me | null>(null)
  const [error, setError] = useState('')
  const [now, setNow] = useState(() => Date.now())

  useEffect(() => {
    const controller = new AbortController()
    apiFetch(session, '/me', { signal: controller.signal }).then(async response => {
      if (!response.ok) throw new Error(`Không đọc được tài khoản (HTTP ${response.status}).`)
      const data: Me = await response.json()
      if (data.tenantId !== session.tenantId) throw new Error('Tài khoản không khớp trường đang đăng nhập.')
      setMe(data)
    }).catch((e: Error) => { if (!controller.signal.aborted) setError(e.message) })
    return () => controller.abort()
  }, [session])

  useEffect(() => {
    const timer = window.setInterval(() => setNow(Date.now()), 1000)
    return () => window.clearInterval(timer)
  }, [])

  const expiresAt = me?.tokenExpiresAt ? Date.parse(me.tokenExpiresAt) : null
  useEffect(() => {
    if (expiresAt !== null && now >= expiresAt) signalUnauthorized('Token đã hết hạn (30 phút). Vui lòng đăng nhập lại.')
  }, [now, expiresAt])

  const tenantClass = `tenant-badge tenant-${(me?.tenantCode ?? session.tenant).replace(/[^a-z0-9]/gi, '')}`
  return <div className="session-bar" role="banner" aria-label="Tài khoản đang đăng nhập">
    {me ? <span className="session-text">
      Đang đăng nhập: <strong>{me.displayName}</strong> ({me.email}) • Vai trò: <strong>{me.role}</strong> • Trường:{' '}
      <span className={tenantClass}>{me.tenantName} [{me.tenantCode.toUpperCase()}]</span>
    </span> : <span className="session-text">{error || 'Đang xác minh tài khoản…'}</span>}
    <span className="session-actions">
      {expiresAt !== null && <span className={expiresAt - now < 5 * 60_000 ? 'token-timer warn' : 'token-timer'} title="Thời hạn token">
        Token còn {remaining(expiresAt - now)}
      </span>}
      <button className="secondary" onClick={onLogout}>Đăng xuất</button>
    </span>
  </div>
}
