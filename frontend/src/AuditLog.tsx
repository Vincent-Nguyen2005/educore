import { useCallback, useEffect, useState } from 'react'
import { apiJson, type AuthSession } from './http'

type Entry = { id: number; tenantId: string; userId: string; actorEmail: string | null; action: string; target: string; payload: string; createdAt: string }

const labels: Record<string, string> = {
  'auth.login': 'Đăng nhập', 'student.create': 'Tạo sinh viên', 'student.update': 'Sửa sinh viên', 'student.delete': 'Xóa sinh viên',
  'grading.formula.create': 'Tạo công thức điểm', 'grading.formula.publish': 'Áp dụng công thức điểm', 'grading.formula.rollback': 'Rollback công thức điểm',
  'plugin.install': 'Cài plugin', 'plugin.enable': 'Bật plugin', 'plugin.disable': 'Tắt plugin', 'plugin.uninstall': 'Gỡ plugin',
}
const vnTime = new Intl.DateTimeFormat('vi-VN', { timeZone: 'Asia/Ho_Chi_Minh', dateStyle: 'short', timeStyle: 'medium' })

export default function AuditLog({ session }: { session: AuthSession }) {
  const [rows, setRows] = useState<Entry[]>([])
  const [error, setError] = useState('')
  const [updatedAt, setUpdatedAt] = useState<Date | null>(null)

  const refresh = useCallback(async () => {
    try {
      const next = await apiJson<Entry[]>(session, '/admin/audit?take=50')
      if (next.some(x => x.tenantId !== session.tenantId)) throw new Error('Nhật ký chứa dữ liệu không thuộc trường đang đăng nhập.')
      setRows(next); setError(''); setUpdatedAt(new Date())
    } catch (e) { setError((e as Error).message) }
  }, [session])

  useEffect(() => {
    void refresh()
    const timer = window.setInterval(() => { if (!document.hidden) void refresh() }, 5000)
    const onVisible = () => { if (!document.hidden) void refresh() }
    document.addEventListener('visibilitychange', onVisible)
    return () => { window.clearInterval(timer); document.removeEventListener('visibilitychange', onVisible) }
  }, [refresh])

  return <section className="panel">
    <div className="panel-heading"><h2>Nhật ký thao tác <span className="count">{rows.length}</span></h2>
      <span className="muted">Tự làm mới mỗi 5 giây khi tab đang hiển thị{updatedAt ? ` · cập nhật ${vnTime.format(updatedAt)}` : ''}</span></div>
    {error && <p className="message error" role="alert">{error}</p>}
    <div className="table-wrap"><table className="audit-table"><thead><tr><th>#</th><th>Thời điểm (giờ VN)</th><th>Người làm</th><th>Hành động</th><th>Đối tượng</th><th>Chi tiết</th></tr></thead>
      <tbody>{rows.map(row => <tr key={row.id}><td>{row.id}</td><td>{vnTime.format(new Date(row.createdAt))}</td><td>{row.actorEmail ?? row.userId}</td>
        <td>{labels[row.action] ?? row.action}</td><td><code>{row.target}</code></td><td><code className="payload">{row.payload}</code></td></tr>)}</tbody></table>
      {rows.length === 0 && !error && <p className="empty">Chưa có thao tác nào.</p>}</div>
  </section>
}
