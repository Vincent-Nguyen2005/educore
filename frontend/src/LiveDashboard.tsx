import { useCallback, useEffect, useState } from 'react'
import { apiFetch } from './http'

type Session = { token: string; tenant: string; tenantId: string }
type Receipt = { id: string; status: string; receivedAt: string }
type Snapshot = {
  tenantId: string; generatedAt: string; students: number; courses: number; lecturers: number; classes: number; exams: number
  activeExams: number; openAttempts: number; riskStudents: number; submissionsToday: number
  receiptsPending: number; receiptsProcessed: number; recentReceipts: Receipt[]
}
type LoadDemo = {
  available?: boolean; run?: string; tenant?: string; count?: number; seconds?: number
  status?: 'preparing' | 'running' | 'complete' | 'failed'; startedAtUtc?: string; passed?: boolean; apiInstances?: number
  started?: number; completed?: number; acknowledged?: number; errors?: number; elapsedSeconds?: number
  requestsStartedWithinSchedule?: number; acknowledgedWithinSchedule?: number; p95Ms?: number | null
  persisted?: number; lostAcknowledged?: number; persistedWithoutClientAck?: number; duplicates?: number
}

export default function LiveDashboard({ session }: { session: Session }) {
  const [snapshot, setSnapshot] = useState<Snapshot | null>(null)
  const [error, setError] = useState('')
  const [refreshing, setRefreshing] = useState(false)
  const [loadDemo, setLoadDemo] = useState<LoadDemo | null>(null)
  const [loadError, setLoadError] = useState('')
  const refresh = useCallback(async (signal?: AbortSignal) => {
    setRefreshing(true)
    try {
      const response = await apiFetch(session, '/admin/dashboard', { signal })
      if (!response.ok) throw new Error(response.status === 401 ? 'Phiên đăng nhập đã hết hạn.' : `Không tải được dữ liệu (HTTP ${response.status}).`)
      const next: Snapshot = await response.json()
      if (next.tenantId !== session.tenantId) throw new Error('Dữ liệu không khớp trường đang đăng nhập.')
      setSnapshot(next)
      setError('')
    } catch (reason) {
      if (!signal?.aborted) setError((reason as Error).message)
    } finally {
      if (!signal?.aborted) setRefreshing(false)
    }
  }, [session])

  useEffect(() => {
    const controller = new AbortController()
    void refresh(controller.signal)
    const timer = window.setInterval(() => {
      if (!document.hidden) void refresh(controller.signal)
    }, 5000)
    return () => { controller.abort(); window.clearInterval(timer) }
  }, [refresh])

  useEffect(() => {
    const controller = new AbortController()
    const poll = async () => {
      try {
        const response = await apiFetch(session, '/admin/load-demo', { signal: controller.signal })
        if (!response.ok) throw new Error(`Không tải được số liệu thử tải (HTTP ${response.status}).`)
        const next: LoadDemo = await response.json()
        if (next.tenant && next.tenant !== session.tenant) throw new Error('Số liệu thử tải sai trường.')
        setLoadDemo(next)
        setLoadError('')
      } catch (reason) { if (!controller.signal.aborted) setLoadError((reason as Error).message) }
    }
    void poll()
    const timer = window.setInterval(() => { if (!document.hidden) void poll() }, 1000)
    return () => { controller.abort(); window.clearInterval(timer) }
  }, [session])

  const cards = snapshot ? [
    ['Sinh viên', snapshot.students], ['Giảng viên', snapshot.lecturers], ['Học phần', snapshot.courses], ['Lớp học phần', snapshot.classes],
    ['Sinh viên nguy cơ', snapshot.riskStudents], ['Bài thi đang mở', snapshot.activeExams], ['Lượt thi chưa nộp', snapshot.openAttempts],
    ['Bài nộp hôm nay (UTC)', snapshot.submissionsToday],
    ['Biên nhận đang xử lý', snapshot.receiptsPending], ['Biên nhận đã xử lý', snapshot.receiptsProcessed],
  ] as const : []
  // ADR-009: PASS = 8.000 request bắt đầu trong lịch 5 giây, 8.000 ACK (202), p95 < 1 s, không mất, không trùng.
  // "ACK trong 5 giây" chỉ là chỉ số phụ: bài gửi ở cuối cửa sổ cần thời gian xử lý > 0 nên không thể đạt 100 %.
  // Nhãn chính lấy từ verdict.passed do bộ sinh tải ghi vào PostgreSQL (bảng load_test_runs, dùng chung mọi replica).
  const loadTargetMet = loadDemo?.status === 'complete' && loadDemo.passed === true
  // Lượt khác cỡ 8.000/5 s vẫn theo verdict.passed nhưng ghi rõ cỡ lượt, để không bị đọc thành "đạt mục tiêu 8.000/5 s".
  const runSize = loadDemo?.count === 8000 && loadDemo.seconds === 5 ? '' : ` · lượt ${loadDemo?.count?.toLocaleString('vi-VN')}/${loadDemo?.seconds} s`
  const ackWindowMet = loadDemo?.status === 'complete' && loadDemo.acknowledgedWithinSchedule === loadDemo.count

  return <div className="stack">
    <section className="panel live-status" aria-live="polite">
      <div><strong>Dữ liệu trực tiếp từ PostgreSQL</strong><p className="muted">Tự cập nhật mỗi 5 giây khi trang đang mở. Chỉ hiển thị dữ liệu trường {session.tenant.toUpperCase()}.</p></div>
      <div><span>{snapshot ? `Cập nhật: ${new Date(snapshot.generatedAt).toLocaleString('vi-VN')}` : 'Chưa có dữ liệu'}</span><button className="secondary" onClick={() => void refresh()} disabled={refreshing}>Làm mới</button></div>
    </section>
    {error && <p className="message error" role="alert">{error} {snapshot && 'Số liệu bên dưới có thể đã cũ.'}</p>}
    {!snapshot && !error && <p className="message" role="status">Đang tải dữ liệu…</p>}
    {snapshot && <>
      <div className="stats live-stats">{cards.map(([label, value]) => <article key={label}><p>{label}</p><strong>{value.toLocaleString('vi-VN')}</strong></article>)}</div>
      <section className="panel load-demo" aria-live="polite">
        <div className="load-demo-heading"><div><p className="eyebrow">KIỂM CHỨNG HIỆU NĂNG</p><h2>Mục tiêu: 8.000 lượt nộp trong 5 giây</h2><p className="muted">Bài thử local của trường {session.tenant.toUpperCase()}; số liệu đo thật, không phải lượt giả lập trên giao diện.</p></div>
          <span className={`load-badge ${loadTargetMet ? 'pass' : 'incomplete'}`}>{loadDemo?.status === 'running' ? 'Đang chạy' : loadDemo?.status === 'preparing' ? 'Đang chuẩn bị' : loadDemo?.status === 'complete' ? loadTargetMet ? `Đạt (ADR-009)${runSize}` : 'Chưa đạt' : loadDemo?.status === 'failed' ? 'Chưa đạt' : 'Chưa có lượt chạy'}</span></div>
        {loadError && <p className="message error" role="alert">{loadError}</p>}
        {loadDemo?.available === false && <p className="muted">Chạy bài thử từ terminal quản trị; trang này sẽ tự hiển thị tiến độ và kết quả. Lệnh: <code>powershell -File tests/run-load-dotnet.ps1 -Count 8000 -Seconds 5 -Tenant {session.tenant}</code></p>}
        {loadDemo?.run && <>
          <p className="muted">Lần chạy: <strong>{loadDemo.count?.toLocaleString('vi-VN')} lượt / {loadDemo.seconds} giây</strong> · Mã <code>{loadDemo.run}</code> · Bắt đầu: {loadDemo.startedAtUtc ? new Date(loadDemo.startedAtUtc).toLocaleString('vi-VN') : '—'} · Đã trôi qua: {loadDemo.elapsedSeconds?.toLocaleString('vi-VN')} giây{loadDemo.apiInstances ? ` · ${loadDemo.apiInstances} API instance trả lời` : ''}</p>
          <div className="load-bars"><div><span>Đã bắt đầu gửi</span><strong>{(loadDemo.started ?? 0).toLocaleString('vi-VN')} / {(loadDemo.count ?? 0).toLocaleString('vi-VN')}</strong><progress max={loadDemo.count || 1} value={loadDemo.started ?? 0} /></div><div><span>HTTP 202 được xác nhận</span><strong>{(loadDemo.acknowledged ?? 0).toLocaleString('vi-VN')} / {(loadDemo.count ?? 0).toLocaleString('vi-VN')}</strong><progress max={loadDemo.count || 1} value={loadDemo.acknowledged ?? 0} /></div></div>
          <div className="load-metrics"><div><span>Lỗi phía client</span><strong>{(loadDemo.errors ?? 0).toLocaleString('vi-VN')}</strong></div><div><span>Bắt đầu trong 5 giây</span><strong>{loadDemo.requestsStartedWithinSchedule === undefined ? 'Đang đo' : loadDemo.requestsStartedWithinSchedule.toLocaleString('vi-VN')}</strong></div><div><span>ACK trong cửa sổ 5 giây (chỉ số phụ)</span><strong>{loadDemo.acknowledgedWithinSchedule === undefined ? 'Đang đo' : `${loadDemo.acknowledgedWithinSchedule.toLocaleString('vi-VN')}${ackWindowMet ? ' ✓' : ''}`}</strong></div><div><span>p95 của ACK</span><strong>{loadDemo.p95Ms == null ? 'Đang đo' : `${loadDemo.p95Ms.toLocaleString('vi-VN')} ms`}</strong></div></div>
          {loadDemo.status === 'complete' && <p className="muted">Đối chiếu PostgreSQL: {loadDemo.persisted?.toLocaleString('vi-VN')} bài lưu bền vững; {loadDemo.lostAcknowledged?.toLocaleString('vi-VN')} receipt đã ACK bị mất; {loadDemo.duplicates?.toLocaleString('vi-VN')} bài trùng; {loadDemo.persistedWithoutClientAck?.toLocaleString('vi-VN')} commit nhưng client không thấy ACK.</p>}
          <p className="muted"><strong>Tiêu chí chính (ADR-009):</strong> {loadDemo.status === 'complete' || loadDemo.status === 'failed' ? (loadTargetMet ? 'ĐẠT' : 'CHƯA ĐẠT') : 'đang đo'}: đủ 8.000 request bắt đầu trong lịch 5 giây, đủ 8.000 ACK, p95 &lt; 1 s, 0 mất, 0 trùng. <strong>Chỉ số phụ:</strong> số ACK nhận được trước giây thứ 5, hiện {loadDemo.acknowledgedWithinSchedule?.toLocaleString('vi-VN') ?? '—'}/{loadDemo.count?.toLocaleString('vi-VN')}. Chỉ số này không thể đạt 100 % về nguyên lý vì bài gửi ở cuối cửa sổ vẫn cần thời gian xử lý lớn hơn 0.</p>
        </>}
      </section>
      <section className="panel"><h2>10 biên nhận gần nhất</h2><p className="muted">Tổng số bài thi: {snapshot.exams.toLocaleString('vi-VN')}</p>
        <div className="table-wrap"><table><thead><tr><th>Mã biên nhận</th><th>Trạng thái</th><th>Thời điểm</th></tr></thead>
          <tbody>{snapshot.recentReceipts.map(item => <tr key={item.id}><td><code>{item.id}</code></td><td>{item.status}</td><td>{new Date(item.receivedAt).toLocaleString('vi-VN')}</td></tr>)}</tbody></table>
          {snapshot.recentReceipts.length === 0 && <p className="empty">Chưa có biên nhận.</p>}</div>
      </section>
    </>}
  </div>
}
