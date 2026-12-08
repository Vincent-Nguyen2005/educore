export type AuthSession = { token: string; tenant: string; tenantId: string }

export const UNAUTHORIZED_EVENT = 'educore:unauthorized'
export const TOAST_EVENT = 'educore:toast'

export function signalUnauthorized(reason: string) {
  window.dispatchEvent(new CustomEvent<string>(UNAUTHORIZED_EVENT, { detail: reason }))
}

export function toast(message: string) {
  window.dispatchEvent(new CustomEvent<string>(TOAST_EVENT, { detail: message }))
}

/**
 * Authenticated fetch for admin pages. The tenant header only selects the route; the server rejects it with 403
 * unless it equals the tenant_id claim of the signed token. A 401 ends the session with an explicit reason, and an
 * X-Audit-Id response header confirms the change was written to the tenant audit log.
 */
export async function apiFetch(session: AuthSession, path: string, init: RequestInit = {}, options: { tenantOverride?: string; quiet401?: boolean } = {}) {
  const response = await fetch(`/api${path}`, {
    cache: 'no-store',
    ...init,
    headers: {
      'Content-Type': 'application/json',
      'X-Tenant-Slug': options.tenantOverride ?? session.tenant,
      Authorization: `Bearer ${session.token}`,
      ...init.headers,
    },
  })
  if (response.status === 401 && !options.quiet401)
    signalUnauthorized('Phiên đăng nhập đã hết hạn hoặc token không còn hợp lệ (HTTP 401). Vui lòng đăng nhập lại.')
  const auditId = response.headers.get('X-Audit-Id')
  if (response.ok && auditId) toast(`Đã lưu • nhật ký #${auditId}`)
  return response
}

export async function apiJson<T>(session: AuthSession, path: string, init: RequestInit = {}): Promise<T> {
  const response = await apiFetch(session, path, init)
  if (!response.ok) {
    if (response.status === 401) throw new Error('Phiên đăng nhập đã hết hạn. Vui lòng đăng nhập lại.')
    if (response.status === 403) throw new Error('Bạn không có quyền truy cập dữ liệu của trường này.')
    if (response.status === 409) throw new Error('Thao tác xung đột với trạng thái hiện tại (HTTP 409).')
    throw new Error(`Yêu cầu thất bại (HTTP ${response.status}).`)
  }
  return response.status === 204 || response.headers.get('Content-Length') === '0' ? undefined as T : response.json() as Promise<T>
}
