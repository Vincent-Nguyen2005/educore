import { FormEvent, type ReactNode, useCallback, useEffect, useState } from 'react'
import { apiFetch, apiJson, type AuthSession } from './http'
import StudentExam from './StudentExam'
import { LecturerAttendance } from './Attendance'

type Ref = { id: string; code?: string; title?: string; name?: string; fullName?: string; studentNumber?: string }
type ClassRow = { id: string; code: string; name: string; courseId: string; courseCode: string; courseTitle: string; semesterId: string; semesterName: string; lecturerId: string | null; lecturerName: string | null; students: number }
type Material = { id: string; title: string; kind: string; url: string | null; fileName: string | null; sizeBytes: number | null; createdAt: string; hasFile: boolean }
type AssignmentRow = { id: string; title: string; description: string; dueAt: string; submissions: number; mine: { id: string; submittedAt: string; plagiarismStatus: string; similarity: number | null } | null }
type SubmissionRow = { id: string; studentNumber: string; fullName: string; submittedAt: string; plagiarismStatus: string; similarity: number | null; plagiarismAttempts: number; plagiarismError: string | null; preview: string }

const vn = (iso: string) => new Date(iso).toLocaleString('vi-VN', { timeZone: 'Asia/Ho_Chi_Minh' })
const kindLabel: Record<string, string> = { pdf: 'PDF', video: 'Video', link: 'Liên kết' }
const plagiarismLabel: Record<string, string> = { Pending: 'Chờ kiểm tra', Checking: 'Đang kiểm tra', Done: 'Đã kiểm tra', Failed: 'Lỗi dịch vụ (DLQ)' }
const toLocalInput = (d: Date) => new Date(d.getTime() - d.getTimezoneOffset() * 60000).toISOString().slice(0, 16)

export function PlagiarismBadge({ status, similarity }: { status: string; similarity: number | null }) {
  const cls = status === 'Done' ? (similarity !== null && similarity >= 50 ? 'bad' : similarity !== null && similarity >= 25 ? 'warn' : 'ok') : status === 'Failed' ? 'bad' : 'warn'
  return <span className={`badge ${cls}`} data-testid="plagiarism">{plagiarismLabel[status] ?? status}{status === 'Done' && similarity !== null ? ` · ${similarity.toLocaleString('vi-VN')}% trùng lặp` : ''}</span>
}

async function openFile(session: AuthSession, material: Material) {
  if (!material.hasFile) { if (material.url) window.open(material.url, '_blank', 'noopener'); return }
  const response = await apiFetch(session, `/materials/${material.id}/file`)
  if (!response.ok) throw new Error(`Không tải được tệp (HTTP ${response.status}).`)
  const url = URL.createObjectURL(await response.blob())
  window.open(url, '_blank', 'noopener')
  setTimeout(() => URL.revokeObjectURL(url), 60000)
}

function useLoad<T>(loader: () => Promise<T>, deps: unknown[]): [T | null, () => Promise<void>, string] {
  const [data, setData] = useState<T | null>(null)
  const [error, setError] = useState('')
  // eslint-disable-next-line react-hooks/exhaustive-deps
  const reload = useCallback(async () => { try { setData(await loader()); setError('') } catch (e) { setError((e as Error).message) } }, deps)
  useEffect(() => { void reload() }, [reload])
  return [data, reload, error]
}

// ---------------- Lớp học phần ----------------
export function ClassesPage({ session, role }: { session: AuthSession; role: string }) {
  const isAdmin = role === 'TenantAdmin'
  const [classes, reload, error] = useLoad(() => apiJson<ClassRow[]>(session, '/classes/'), [session])
  const [refs, setRefs] = useState<{ courses: Ref[]; semesters: Ref[]; lecturers: Ref[] }>({ courses: [], semesters: [], lecturers: [] })
  const [form, setForm] = useState({ code: '', name: '', courseId: '', semesterId: '', lecturerId: '' })
  const [editing, setEditing] = useState<string | null>(null)
  const [selected, setSelected] = useState<string | null>(null)
  const [message, setMessage] = useState('')
  useEffect(() => {
    if (!isAdmin) return
    Promise.all([apiJson<Ref[]>(session, '/courses/'), apiJson<Ref[]>(session, '/semesters/'), apiJson<Ref[]>(session, '/lecturers/')])
      .then(([courses, semesters, lecturers]) => setRefs({ courses, semesters, lecturers })).catch((e: Error) => setMessage(e.message))
  }, [session, isAdmin])
  async function save(event: FormEvent) {
    event.preventDefault(); setMessage('')
    try {
      await apiJson(session, editing ? `/classes/${editing}` : '/classes/', { method: editing ? 'PUT' : 'POST', body: JSON.stringify({ ...form, lecturerId: form.lecturerId || null }) })
      setForm({ code: '', name: '', courseId: '', semesterId: '', lecturerId: '' }); setEditing(null); await reload()
    } catch (e) { setMessage((e as Error).message) }
  }
  async function remove(id: string) {
    if (!confirm('Xóa lớp học phần này?')) return
    try { await apiJson(session, `/classes/${id}`, { method: 'DELETE' }); if (selected === id) setSelected(null); await reload() } catch (e) { setMessage((e as Error).message) }
  }
  const current = classes?.find(c => c.id === selected)
  return <div className="stack">
    {(error || message) && <p className="message error" role="alert">{error || message}</p>}
    {isAdmin && <section className="panel"><h2>{editing ? 'Sửa lớp học phần' : 'Thêm lớp học phần'}</h2>
      <form className="inline-form" onSubmit={save}>
        <label>Mã lớp<input required maxLength={64} value={form.code} onChange={e => setForm({ ...form, code: e.target.value })} /></label>
        <label>Tên lớp<input required maxLength={200} value={form.name} onChange={e => setForm({ ...form, name: e.target.value })} /></label>
        <label>Học phần<select required value={form.courseId} onChange={e => setForm({ ...form, courseId: e.target.value })}><option value="">— chọn —</option>{refs.courses.map(c => <option key={c.id} value={c.id}>{c.code} – {c.title}</option>)}</select></label>
        <label>Học kỳ<select required value={form.semesterId} onChange={e => setForm({ ...form, semesterId: e.target.value })}><option value="">— chọn —</option>{refs.semesters.map(s => <option key={s.id} value={s.id}>{s.name}</option>)}</select></label>
        <label>Giảng viên<select value={form.lecturerId} onChange={e => setForm({ ...form, lecturerId: e.target.value })}><option value="">— chưa phân công —</option>{refs.lecturers.map(l => <option key={l.id} value={l.id}>{l.fullName}</option>)}</select></label>
        <button className="primary">Lưu</button>{editing && <button type="button" className="secondary" onClick={() => { setEditing(null); setForm({ code: '', name: '', courseId: '', semesterId: '', lecturerId: '' }) }}>Hủy</button>}
      </form></section>}
    <section className="panel"><h2>Lớp học phần <span className="count">{classes?.length ?? 0}</span></h2>
      <div className="table-wrap"><table><thead><tr><th>Mã lớp</th><th>Tên lớp</th><th>Học phần</th><th>Học kỳ</th><th>Giảng viên</th><th>Sĩ số</th><th>Thao tác</th></tr></thead>
        <tbody>{classes?.map(c => <tr key={c.id} className={c.id === selected ? 'selected' : ''}><td>{c.code}</td><td>{c.name}</td><td>{c.courseCode}</td><td>{c.semesterName}</td><td>{c.lecturerName ?? '—'}</td><td>{c.students}</td>
          <td><button className="text-button" onClick={() => setSelected(c.id)}>Chi tiết</button>
            {isAdmin && <><button className="text-button" onClick={() => { setEditing(c.id); setForm({ code: c.code, name: c.name, courseId: c.courseId, semesterId: c.semesterId, lecturerId: c.lecturerId ?? '' }) }}>Sửa</button>
              <button className="text-button danger" onClick={() => remove(c.id)}>Xóa</button></>}</td></tr>)}</tbody></table>
        {classes?.length === 0 && <p className="empty">Chưa có lớp học phần.</p>}</div></section>
    {current && <ClassDetail key={current.id} session={session} cls={current} isAdmin={isAdmin} canManage={role !== 'Registrar'} onChanged={reload} />}
  </div>
}

function ClassDetail({ session, cls, isAdmin, canManage, onChanged }: { session: AuthSession; cls: ClassRow; isAdmin: boolean; canManage: boolean; onChanged: () => Promise<void> }) {
  const [tab, setTab] = useState<'students' | 'materials' | 'assignments' | 'attendance'>('students')
  return <section className="panel"><h2>{cls.code} – {cls.name}</h2>
    <div className="tabs">{([['students', 'Sinh viên'], ['materials', 'Tài liệu & video'], ['assignments', 'Bài tập & đạo văn'], ...(canManage ? [['attendance', 'Điểm danh QR']] as const : [])] as const).map(([k, l]) =>
      <button key={k} className={tab === k ? 'active' : ''} onClick={() => setTab(k)}>{l}</button>)}</div>
    {tab === 'students' && <Enrollment session={session} cls={cls} isAdmin={isAdmin} onChanged={onChanged} />}
    {tab === 'materials' && <Materials session={session} classId={cls.id} canManage={canManage} />}
    {tab === 'assignments' && <Assignments session={session} classId={cls.id} canManage={canManage} />}
    {tab === 'attendance' && canManage && <LecturerAttendance session={session} classId={cls.id} />}
  </section>
}

function Enrollment({ session, cls, isAdmin, onChanged }: { session: AuthSession; cls: ClassRow; isAdmin: boolean; onChanged: () => Promise<void> }) {
  const [enrolled, reload, error] = useLoad(() => apiJson<Ref[]>(session, `/classes/${cls.id}/students`), [session, cls.id])
  const [all, setAll] = useState<Ref[]>([])
  const [pick, setPick] = useState<string[]>([])
  const [message, setMessage] = useState('')
  useEffect(() => { if (isAdmin) apiJson<Ref[]>(session, '/students/').then(setAll).catch(() => {}) }, [session, isAdmin])
  const available = all.filter(s => !enrolled?.some(e => e.id === s.id))
  async function add() {
    try { await apiJson(session, `/classes/${cls.id}/enrollments`, { method: 'POST', body: JSON.stringify({ studentIds: pick }) }); setPick([]); await reload(); await onChanged() } catch (e) { setMessage((e as Error).message) }
  }
  async function remove(id: string) {
    try { await apiJson(session, `/classes/${cls.id}/enrollments/${id}`, { method: 'DELETE' }); await reload(); await onChanged() } catch (e) { setMessage((e as Error).message) }
  }
  return <div>
    {(error || message) && <p className="message error">{error || message}</p>}
    {isAdmin && <div className="inline-form"><label>Ghi danh sinh viên<select multiple size={5} value={pick} onChange={e => setPick([...e.target.selectedOptions].map(o => o.value))}>
      {available.map(s => <option key={s.id} value={s.id}>{s.studentNumber} – {s.fullName}</option>)}</select></label>
      <button className="primary" disabled={pick.length === 0} onClick={add}>Ghi danh {pick.length > 0 ? `(${pick.length})` : ''}</button></div>}
    <div className="table-wrap"><table><thead><tr><th>MSSV</th><th>Họ và tên</th>{isAdmin && <th>Thao tác</th>}</tr></thead>
      <tbody>{enrolled?.map(s => <tr key={s.id}><td>{s.studentNumber}</td><td>{s.fullName}</td>{isAdmin && <td><button className="text-button danger" onClick={() => remove(s.id)}>Hủy ghi danh</button></td>}</tr>)}</tbody></table></div>
  </div>
}

export function Materials({ session, classId, canManage }: { session: AuthSession; classId: string; canManage: boolean }) {
  const [items, reload, error] = useLoad(() => apiJson<Material[]>(session, `/classes/${classId}/materials`), [session, classId])
  const [form, setForm] = useState({ title: '', kind: 'link', url: '' })
  const [file, setFile] = useState<File | null>(null)
  const [message, setMessage] = useState('')
  async function addLink(event: FormEvent) {
    event.preventDefault(); setMessage('')
    try { await apiJson(session, `/classes/${classId}/materials`, { method: 'POST', body: JSON.stringify(form) }); setForm({ title: '', kind: 'link', url: '' }); await reload() } catch (e) { setMessage((e as Error).message) }
  }
  async function upload(event: FormEvent) {
    event.preventDefault(); setMessage('')
    if (!file) return
    const body = new FormData(); body.append('title', form.title || file.name); body.append('file', file)
    const response = await fetch(`/api/classes/${classId}/materials/upload`, { method: 'POST', body, headers: { 'X-Tenant-Slug': session.tenant, Authorization: `Bearer ${session.token}` } })
    if (!response.ok) { setMessage(response.status === 413 ? 'Tệp vượt quá 10 MB.' : response.status === 415 ? 'Chỉ nhận PDF, MP4, WEBM.' : `Tải lên thất bại (HTTP ${response.status}).`); return }
    setFile(null); setForm({ title: '', kind: 'link', url: '' }); await reload()
  }
  return <div>
    {(error || message) && <p className="message error">{error || message}</p>}
    {canManage && <><form className="inline-form" onSubmit={addLink}>
      <label>Tiêu đề<input required maxLength={200} value={form.title} onChange={e => setForm({ ...form, title: e.target.value })} /></label>
      <label>Loại<select value={form.kind} onChange={e => setForm({ ...form, kind: e.target.value })}><option value="link">Liên kết</option><option value="video">Video</option><option value="pdf">PDF</option></select></label>
      <label>URL<input type="url" value={form.url} onChange={e => setForm({ ...form, url: e.target.value })} placeholder="https://…" /></label>
      <button className="primary" disabled={!form.url}>Thêm liên kết</button></form>
      <form className="inline-form" onSubmit={upload}><label>Tải tệp lên (PDF/MP4/WEBM ≤ 10 MB)<input type="file" accept=".pdf,.mp4,.webm" onChange={e => setFile(e.target.files?.[0] ?? null)} /></label>
        <button className="secondary" disabled={!file}>Tải lên</button></form></>}
    <div className="table-wrap"><table><thead><tr><th>Tiêu đề</th><th>Loại</th><th>Nguồn</th><th>Ngày thêm</th><th></th></tr></thead>
      <tbody>{items?.map(m => <tr key={m.id}><td>{m.title}</td><td><span className="badge">{kindLabel[m.kind] ?? m.kind}</span></td>
        <td>{m.hasFile ? `${m.fileName} (${((m.sizeBytes ?? 0) / 1024).toFixed(0)} KB)` : <code>{m.url}</code>}</td><td>{vn(m.createdAt)}</td>
        <td><button className="text-button" onClick={() => openFile(session, m).catch((e: Error) => setMessage(e.message))}>Mở</button></td></tr>)}</tbody></table>
      {items?.length === 0 && <p className="empty">Chưa có tài liệu.</p>}</div>
  </div>
}

function Assignments({ session, classId, canManage }: { session: AuthSession; classId: string; canManage: boolean }) {
  const [items, reload, error] = useLoad(() => apiJson<AssignmentRow[]>(session, `/classes/${classId}/assignments`), [session, classId])
  const [form, setForm] = useState({ title: '', description: '', dueAt: toLocalInput(new Date(Date.now() + 7 * 86400000)) })
  const [open, setOpen] = useState<string | null>(null)
  const [message, setMessage] = useState('')
  async function create(event: FormEvent) {
    event.preventDefault()
    try { await apiJson(session, `/classes/${classId}/assignments`, { method: 'POST', body: JSON.stringify({ ...form, dueAt: new Date(form.dueAt).toISOString() }) }); setForm({ ...form, title: '', description: '' }); await reload() } catch (e) { setMessage((e as Error).message) }
  }
  return <div>
    {(error || message) && <p className="message error">{error || message}</p>}
    {canManage && <form className="inline-form" onSubmit={create}>
      <label>Tên bài tập<input required maxLength={200} value={form.title} onChange={e => setForm({ ...form, title: e.target.value })} /></label>
      <label>Mô tả<input maxLength={4000} value={form.description} onChange={e => setForm({ ...form, description: e.target.value })} /></label>
      <label>Hạn nộp<input type="datetime-local" required value={form.dueAt} onChange={e => setForm({ ...form, dueAt: e.target.value })} /></label>
      <button className="primary">Tạo bài tập</button></form>}
    <div className="table-wrap"><table><thead><tr><th>Bài tập</th><th>Hạn nộp</th><th>Đã nộp</th><th></th></tr></thead>
      <tbody>{items?.map(a => <tr key={a.id}><td>{a.title}</td><td>{vn(a.dueAt)}</td><td>{a.submissions}</td><td><button className="text-button" onClick={() => setOpen(open === a.id ? null : a.id)}>{open === a.id ? 'Ẩn' : 'Xem bài nộp'}</button></td></tr>)}</tbody></table></div>
    {open && <Submissions session={session} assignmentId={open} />}
  </div>
}

function Submissions({ session, assignmentId }: { session: AuthSession; assignmentId: string }) {
  const [rows, reload] = useLoad(() => apiJson<SubmissionRow[]>(session, `/assignments/${assignmentId}/submissions`), [session, assignmentId])
  useEffect(() => { const t = setInterval(() => { if (!document.hidden) void reload() }, 3000); return () => clearInterval(t) }, [reload])
  return <div className="table-wrap"><h3>Bài nộp (tự làm mới 3 giây)</h3><table><thead><tr><th>MSSV</th><th>Họ tên</th><th>Nộp lúc</th><th>Kiểm tra đạo văn</th><th>Lần gọi</th><th>Nội dung</th></tr></thead>
    <tbody>{rows?.map(r => <tr key={r.id}><td>{r.studentNumber}</td><td>{r.fullName}</td><td>{vn(r.submittedAt)}</td><td><PlagiarismBadge status={r.plagiarismStatus} similarity={r.similarity} />{r.plagiarismError && <small className="muted"> {r.plagiarismError}</small>}</td><td>{r.plagiarismAttempts}</td><td>{r.preview}</td></tr>)}</tbody></table>
    {rows?.length === 0 && <p className="empty">Chưa có bài nộp.</p>}</div>
}

// ---------------- Bài thi ----------------
type ExamRow = { id: string; title: string; opensAt: string; closesAt: string; durationMinutes: number; published: boolean; classId: string | null; classCode: string | null; questions: number; attempts: number; submitted: number }
type ExamDetail = { exam: ExamRow; questions: { id: string; prompt: string; options: { key: string; text: string }[]; correctAnswer: string | null; multiple: boolean; points: number }[] }
type ResultRow = { attemptId: string; studentNumber: string; fullName: string; status: string; score: number | null; maxScore: number | null; receivedAt: string | null }

export function ExamsPage({ session }: { session: AuthSession }) {
  const [exams, reload, error] = useLoad(() => apiJson<ExamRow[]>(session, '/exams/'), [session])
  const [classes] = useLoad(() => apiJson<ClassRow[]>(session, '/classes/'), [session])
  const now = new Date()
  const [form, setForm] = useState({ title: '', classId: '', opensAt: toLocalInput(now), closesAt: toLocalInput(new Date(now.getTime() + 2 * 3600000)), durationMinutes: 45 })
  const [selected, setSelected] = useState<string | null>(null)
  const [message, setMessage] = useState('')
  async function create(event: FormEvent) {
    event.preventDefault(); setMessage('')
    try {
      const created = await apiJson<{ id: string }>(session, '/exams/', { method: 'POST', body: JSON.stringify({ title: form.title, classId: form.classId, opensAt: new Date(form.opensAt).toISOString(), closesAt: new Date(form.closesAt).toISOString(), durationMinutes: form.durationMinutes, published: false }) })
      setForm({ ...form, title: '' }); await reload(); setSelected(created.id)
    } catch (e) { setMessage((e as Error).message) }
  }
  return <div className="stack">
    {(error || message) && <p className="message error" role="alert">{error || message}</p>}
    <section className="panel"><h2>Tạo bài thi trắc nghiệm</h2>
      <form className="inline-form" onSubmit={create} aria-label="Tạo bài thi">
        <label>Tên bài thi<input required maxLength={200} value={form.title} onChange={e => setForm({ ...form, title: e.target.value })} /></label>
        <label>Lớp<select required value={form.classId} onChange={e => setForm({ ...form, classId: e.target.value })}><option value="">— chọn lớp —</option>{classes?.map(c => <option key={c.id} value={c.id}>{c.code} – {c.name}</option>)}</select></label>
        <label>Mở lúc<input type="datetime-local" required value={form.opensAt} onChange={e => setForm({ ...form, opensAt: e.target.value })} /></label>
        <label>Đóng lúc<input type="datetime-local" required value={form.closesAt} onChange={e => setForm({ ...form, closesAt: e.target.value })} /></label>
        <label>Thời lượng (phút)<input type="number" min={1} max={600} required value={form.durationMinutes} onChange={e => setForm({ ...form, durationMinutes: Number(e.target.value) })} /></label>
        <button className="primary">Tạo bài thi</button></form></section>
    <section className="panel"><h2>Danh sách bài thi <span className="count">{exams?.length ?? 0}</span></h2>
      <div className="table-wrap"><table><thead><tr><th>Bài thi</th><th>Lớp</th><th>Mở</th><th>Đóng</th><th>Thời lượng</th><th>Câu hỏi</th><th>Đã nộp</th><th>Trạng thái</th><th></th></tr></thead>
        <tbody>{exams?.map(e => <tr key={e.id}><td>{e.title}</td><td>{e.classCode ?? '—'}</td><td>{vn(e.opensAt)}</td><td>{vn(e.closesAt)}</td><td>{e.durationMinutes}'</td><td>{e.questions}</td><td>{e.submitted}/{e.attempts}</td>
          <td><span className={`badge ${e.published ? 'ok' : 'warn'}`}>{e.published ? 'Đã xuất bản' : 'Bản nháp'}</span></td><td><button className="text-button" onClick={() => setSelected(e.id)}>Mở</button></td></tr>)}</tbody></table></div></section>
    {selected && <ExamEditor key={selected} session={session} examId={selected} onChanged={reload} />}
  </div>
}

function ExamEditor({ session, examId, onChanged }: { session: AuthSession; examId: string; onChanged: () => Promise<void> }) {
  const [detail, reload, error] = useLoad(() => apiJson<ExamDetail>(session, `/exams/${examId}`), [session, examId])
  const [results, reloadResults] = useLoad(() => apiJson<ResultRow[]>(session, `/exams/${examId}/results`), [session, examId])
  const [q, setQ] = useState({ prompt: '', options: ['', '', '', ''], correct: [] as string[], points: 1 })
  const [message, setMessage] = useState('')
  useEffect(() => { const t = setInterval(() => { if (!document.hidden) void reloadResults() }, 3000); return () => clearInterval(t) }, [reloadResults])
  async function addQuestion(event: FormEvent) {
    event.preventDefault(); setMessage('')
    const options = q.options.map(x => x.trim()).filter(Boolean)
    try {
      await apiJson(session, `/exams/${examId}/questions`, { method: 'POST', body: JSON.stringify({ prompt: q.prompt, options, correctAnswer: q.correct.join(','), points: q.points }) })
      setQ({ prompt: '', options: ['', '', '', ''], correct: [], points: 1 }); await reload(); await onChanged()
    } catch (e) { setMessage((e as Error).message) }
  }
  async function publish() {
    try { await apiJson(session, `/exams/${examId}/publish`, { method: 'POST' }); await reload(); await reloadResults(); await onChanged() } catch (e) { setMessage((e as Error).message) }
  }
  if (!detail) return error ? <p className="message error">{error}</p> : null
  return <section className="panel"><h2>{detail.exam.title} <span className={`badge ${detail.exam.published ? 'ok' : 'warn'}`}>{detail.exam.published ? 'Đã xuất bản' : 'Bản nháp'}</span></h2>
    {message && <p className="message error">{message}</p>}
    <h3>Ngân hàng câu hỏi ({detail.questions.length})</h3>
    <ol>{detail.questions.map(x => <li key={x.id}>{x.prompt} {x.multiple && <em>(nhiều đáp án)</em>} · đáp án <strong>{x.correctAnswer}</strong> · {x.points} điểm
      <ul>{x.options.map(o => <li key={o.key}>{o.key}. {o.text}</li>)}</ul></li>)}</ol>
    <form className="stack" onSubmit={addQuestion} aria-label="Thêm câu hỏi">
      <label>Câu hỏi<input required maxLength={2000} value={q.prompt} onChange={e => setQ({ ...q, prompt: e.target.value })} /></label>
      {q.options.map((value, i) => { const key = String.fromCharCode(65 + i); return <div key={key} className="inline-form">
        <label>Phương án {key}<input value={value} onChange={e => setQ({ ...q, options: q.options.map((o, j) => j === i ? e.target.value : o) })} /></label>
        <label className="checkbox"><input type="checkbox" checked={q.correct.includes(key)} onChange={e => setQ({ ...q, correct: e.target.checked ? [...q.correct, key].sort() : q.correct.filter(k => k !== key) })} /> Đúng</label></div> })}
      <div className="inline-form"><label>Điểm<input type="number" min={0.25} step={0.25} value={q.points} onChange={e => setQ({ ...q, points: Number(e.target.value) })} /></label>
        <button className="secondary" disabled={q.correct.length === 0}>Thêm câu hỏi</button>
        {!detail.exam.published && <button type="button" className="primary" disabled={detail.questions.length === 0} onClick={publish}>Xuất bản bài thi</button>}</div>
    </form>
    <h3>Kết quả (chấm tự động bởi worker, tự làm mới 3 giây)</h3>
    <div className="table-wrap"><table data-testid="exam-results"><thead><tr><th>MSSV</th><th>Họ tên</th><th>Trạng thái</th><th>Điểm</th><th>Nộp lúc</th></tr></thead>
      <tbody>{results?.map(r => <tr key={r.attemptId}><td>{r.studentNumber}</td><td>{r.fullName}</td><td>{r.status === 'Submitted' ? 'Đã nộp' : 'Chưa nộp'}</td>
        <td>{r.score !== null && r.maxScore ? `${r.score}/${r.maxScore} (${(r.score / r.maxScore * 10).toLocaleString('vi-VN', { maximumFractionDigits: 2 })})` : r.status === 'Submitted' ? 'Đang chấm…' : '—'}</td><td>{r.receivedAt ? vn(r.receivedAt) : '—'}</td></tr>)}</tbody></table></div>
  </section>
}

// ---------------- Bảng điểm ----------------
type Book = { classId: string; classCode: string; className: string; formula: { version: number; description: string } | null; exams: { id: string; title: string }[];
  rows: { studentId: string; studentNumber: string; fullName: string; attendance: number | null; midterm: number | null; final: number | null; examScores: Record<string, number>; total: number | null; projected: boolean }[] }

export function GradebookPage({ session, role }: { session: AuthSession; role: string }) {
  const [classes] = useLoad(() => apiJson<ClassRow[]>(session, '/classes/'), [session])
  const [classId, setClassId] = useState('')
  useEffect(() => { if (!classId && classes?.length) setClassId(classes[0].id) }, [classes, classId])
  const [book, reload, error] = useLoad(() => classId ? apiJson<Book>(session, `/classes/${classId}/gradebook`) : Promise.resolve(null), [session, classId])
  const [edits, setEdits] = useState<Record<string, { attendance: string; midterm: string; final: string }>>({})
  const [message, setMessage] = useState('')
  const canEdit = role !== 'Registrar'
  const num = (v: string) => v.trim() === '' ? null : Number(v.replace(',', '.'))
  async function saveRow(studentId: string) {
    const e = edits[studentId]; if (!e) return
    try { await apiJson(session, `/classes/${classId}/grades/${studentId}`, { method: 'PUT', body: JSON.stringify({ attendance: num(e.attendance), midterm: num(e.midterm), final: num(e.final) }) })
      setEdits(x => { const n = { ...x }; delete n[studentId]; return n }); await reload() } catch (err) { setMessage((err as Error).message) }
  }
  async function exportCsv() {
    const response = await apiFetch(session, `/classes/${classId}/gradebook.csv`)
    if (!response.ok) { setMessage(`Xuất CSV thất bại (HTTP ${response.status}).`); return }
    const url = URL.createObjectURL(await response.blob())
    const a = document.createElement('a'); a.href = url; a.download = `bang-diem-${book?.classCode ?? 'lop'}-v${book?.formula?.version}.csv`; a.click()
    setTimeout(() => URL.revokeObjectURL(url), 10000)
  }
  const fmt = (v: number | null | undefined) => v === null || v === undefined ? '—' : v.toLocaleString('vi-VN', { maximumFractionDigits: 2 })
  return <div className="stack">
    {(error || message) && <p className="message error">{error || message}</p>}
    <section className="panel"><div className="inline-form"><label>Lớp<select value={classId} onChange={e => setClassId(e.target.value)}>{classes?.map(c => <option key={c.id} value={c.id}>{c.code} – {c.name}</option>)}</select></label>
      <button className="secondary" disabled={!book} onClick={exportCsv}>Xuất CSV</button></div>
      {book && <p className="muted" data-testid="formula-version">Tính bằng công thức hiện hành <strong>v{book.formula?.version}</strong>: <code>{book.formula?.description}</code>. Thiếu điểm cuối kỳ thì “dự kiến” lấy cuối kỳ = giữa kỳ.</p>}</section>
    {book && <section className="panel"><h2>Bảng điểm {book.classCode} <span className="count">{book.rows.length}</span></h2>
      <div className="table-wrap"><table data-testid="gradebook"><thead><tr><th>MSSV</th><th>Họ tên</th><th>Chuyên cần</th><th>Giữa kỳ</th><th>Cuối kỳ</th>{book.exams.map(x => <th key={x.id}>{x.title}</th>)}<th>Tổng (v{book.formula?.version})</th>{canEdit && <th></th>}</tr></thead>
        <tbody>{book.rows.map(r => { const e = edits[r.studentId]; const cell = (k: 'attendance' | 'midterm' | 'final') => canEdit
          ? <input className="grade-input" value={e ? e[k] : r[k]?.toString() ?? ''} onChange={ev => setEdits(x => ({ ...x, [r.studentId]: { ...(x[r.studentId] ?? { attendance: r.attendance?.toString() ?? '', midterm: r.midterm?.toString() ?? '', final: r.final?.toString() ?? '' }), [k]: ev.target.value } }))} />
          : fmt(r[k])
          return <tr key={r.studentId}><td>{r.studentNumber}</td><td>{r.fullName}</td><td>{cell('attendance')}</td><td>{cell('midterm')}</td><td>{cell('final')}</td>
            {book.exams.map(x => <td key={x.id} data-exam={x.id}>{fmt(r.examScores[x.id])}</td>)}
            <td><strong>{fmt(r.total)}</strong>{r.projected && r.total !== null && <span className="badge warn"> dự kiến</span>}</td>
            {canEdit && <td>{e && <button className="text-button" onClick={() => saveRow(r.studentId)}>Lưu</button>}</td>}</tr> })}</tbody></table></div></section>}
  </div>
}

// ---------------- Cảnh báo ----------------
type RiskItem = { studentId: string; studentNumber: string; fullName: string; classCode: string; projected: number | null; absencePct: number; missing: number; reasons: string[] }
export function RiskPage({ session, role }: { session: AuthSession; role: string }) {
  const [data, reload, error] = useLoad(() => apiJson<{ rule: { minProjected: number; maxAbsencePct: number; maxMissing: number }; items: RiskItem[] }>(session, '/risk'), [session])
  const [rule, setRule] = useState<{ minProjected: number; maxAbsencePct: number; maxMissing: number } | null>(null)
  useEffect(() => { if (data && !rule) setRule(data.rule) }, [data, rule])
  const [message, setMessage] = useState('')
  async function save(event: FormEvent) {
    event.preventDefault()
    try { await apiJson(session, '/risk/rules', { method: 'PUT', body: JSON.stringify(rule) }); await reload() } catch (e) { setMessage((e as Error).message) }
  }
  return <div className="stack">
    {(error || message) && <p className="message error">{error || message}</p>}
    {rule && <section className="panel"><h2>Quy tắc cảnh báo của trường</h2>
      <form className="inline-form" onSubmit={save}>
        <label>Điểm dự kiến dưới<input type="number" step={0.1} min={0} max={10} disabled={role !== 'TenantAdmin'} value={rule.minProjected} onChange={e => setRule({ ...rule, minProjected: Number(e.target.value) })} /></label>
        <label>Vắng quá (%)<input type="number" step={1} min={0} max={100} disabled={role !== 'TenantAdmin'} value={rule.maxAbsencePct} onChange={e => setRule({ ...rule, maxAbsencePct: Number(e.target.value) })} /></label>
        <label>Không nộp từ (bài)<input type="number" min={1} max={50} disabled={role !== 'TenantAdmin'} value={rule.maxMissing} onChange={e => setRule({ ...rule, maxMissing: Number(e.target.value) })} /></label>
        {role === 'TenantAdmin' && <button className="primary">Lưu quy tắc</button>}</form></section>}
    <section className="panel"><h2>Sinh viên có nguy cơ rớt môn <span className="count" data-testid="risk-count">{data?.items.length ?? 0}</span></h2>
      <div className="table-wrap"><table><thead><tr><th>MSSV</th><th>Họ tên</th><th>Lớp</th><th>Điểm dự kiến</th><th>Vắng</th><th>Thiếu bài</th><th>Lý do</th></tr></thead>
        <tbody>{data?.items.map(r => <tr key={`${r.studentId}-${r.classCode}`}><td>{r.studentNumber}</td><td>{r.fullName}</td><td>{r.classCode}</td><td>{r.projected?.toLocaleString('vi-VN') ?? '—'}</td><td>{r.absencePct.toLocaleString('vi-VN')}%</td><td>{r.missing}</td>
          <td><ul className="risk-reasons">{r.reasons.map(x => <li key={x}>{x}</li>)}</ul></td></tr>)}</tbody></table>
        {data?.items.length === 0 && <p className="empty">Không có sinh viên nào vượt ngưỡng.</p>}</div></section>
  </div>
}

// ---------------- Sinh viên ----------------
type MyExam = { examId: string; title: string; classCode: string; opensAt: string; closesAt: string; durationMinutes: number; attemptId: string | null; status: string | null; open: boolean; score: number | null; maxScore: number | null; graded: boolean }
type MyClass = { id: string; code: string; name: string; courseTitle: string; lecturerName: string | null }

function resumableAttempt(session: AuthSession & { studentId: string | null }): string | null {
  try {
    const pointer = JSON.parse(localStorage.getItem(`educore:last-attempt:${session.tenantId}:${session.studentId}`) || 'null') as { examId: string; attemptId: string } | null
    if (!pointer?.attemptId) return null
    const draft = JSON.parse(localStorage.getItem(`educore:exam:${session.tenantId}:${session.studentId}:${pointer.examId}:${pointer.attemptId}`) || 'null') as { sequence?: number; receiptId?: string } | null
    return draft && !draft.receiptId && (draft.sequence ?? 0) > 0 ? pointer.attemptId : null
  } catch { return null }
}

export function StudentHome({ session, email, onLogout, extraTabs }: { session: AuthSession & { role: string; studentId: string | null }; email: string; onLogout: () => void; extraTabs?: { key: string; label: string; render: () => ReactNode }[] }) {
  const [tab, setTab] = useState('exams')
  const [exams, reloadExams, examError] = useLoad(() => apiJson<MyExam[]>(session, '/my/exams'), [session])
  const [classes] = useLoad(() => apiJson<MyClass[]>(session, '/my/classes'), [session])
  // After a crash / browser restart, reopen the attempt that was in progress on this device (its draft is local).
  const [attempt, setAttempt] = useState<string | null>(() => resumableAttempt(session))
  useEffect(() => { if (tab !== 'exams' || attempt) return; const t = setInterval(() => { if (!document.hidden) void reloadExams() }, 4000); return () => clearInterval(t) }, [tab, attempt, reloadExams])
  const tabs = [['exams', 'Bài thi'], ['assignments', 'Bài tập'], ['materials', 'Tài liệu'], ...(extraTabs ?? []).map(x => [x.key, x.label])]
  return <main className="content" style={{ maxWidth: 980, margin: 'auto' }}>
    <header><div><p className="eyebrow">EDUCORE / {session.tenant.toUpperCase()} / SINH VIÊN</p><h1>Xin chào, {email}</h1></div><button className="secondary" onClick={onLogout}>Đăng xuất</button></header>
    <div className="tabs" role="tablist">{tabs.map(([k, l]) => <button key={k} role="tab" className={tab === k ? 'active' : ''} onClick={() => { setTab(k); setAttempt(null) }}>{l}</button>)}</div>
    {tab === 'exams' && !attempt && <section className="panel"><h2>Bài thi của tôi</h2>{examError && <p className="message error">{examError}</p>}
      <div className="table-wrap"><table data-testid="my-exams"><thead><tr><th>Bài thi</th><th>Lớp</th><th>Đóng lúc</th><th>Trạng thái</th><th>Điểm</th><th></th></tr></thead>
        <tbody>{exams?.map(x => <tr key={x.examId}><td>{x.title}</td><td>{x.classCode}</td><td>{vn(x.closesAt)}</td>
          <td>{x.status === 'Submitted' ? 'Đã nộp' : x.open ? 'Đang mở' : new Date(x.opensAt) > new Date() ? 'Chưa mở' : 'Đã đóng'}</td>
          <td>{x.score !== null && x.maxScore ? `${x.score}/${x.maxScore}` : x.status === 'Submitted' ? 'Đang chấm…' : '—'}</td>
          <td>{x.attemptId && x.open && x.status !== 'Submitted' && <button className="primary" onClick={() => setAttempt(x.attemptId)}>Làm bài</button>}</td></tr>)}</tbody></table>
        {exams?.length === 0 && <p className="empty">Chưa có bài thi.</p>}</div></section>}
    {tab === 'exams' && attempt && <><button className="secondary" onClick={() => { setAttempt(null); void reloadExams() }}>← Danh sách bài thi</button>
      <StudentExam session={session as never} email={email} onLogout={onLogout} initialAttemptId={attempt} embedded /></>}
    {tab === 'assignments' && classes?.map(c => <StudentAssignments key={c.id} session={session} cls={c} />)}
    {tab === 'materials' && classes?.map(c => <section key={c.id} className="panel"><h2>{c.code} – {c.courseTitle}</h2><Materials session={session} classId={c.id} canManage={false} /></section>)}
    {extraTabs?.filter(x => x.key === tab).map(x => <div key={x.key}>{x.render()}</div>)}
  </main>
}

function StudentAssignments({ session, cls }: { session: AuthSession; cls: MyClass }) {
  const [items, reload] = useLoad(() => apiJson<AssignmentRow[]>(session, `/classes/${cls.id}/assignments`), [session, cls.id])
  const [drafts, setDrafts] = useState<Record<string, string>>({})
  const [message, setMessage] = useState('')
  useEffect(() => { const t = setInterval(() => { if (!document.hidden) void reload() }, 3000); return () => clearInterval(t) }, [reload])
  async function submit(id: string) {
    setMessage('')
    try { await apiJson(session, `/assignments/${id}/submit`, { method: 'POST', body: JSON.stringify({ content: drafts[id] }) }); setDrafts(d => ({ ...d, [id]: '' })); await reload(); setMessage('Đã nộp bài. Kết quả kiểm tra đạo văn sẽ hiện sau vài giây.') }
    catch (e) { setMessage((e as Error).message) }
  }
  if (!items?.length) return null
  return <section className="panel"><h2>{cls.code} – {cls.courseTitle}</h2>{message && <p className="message">{message}</p>}
    {items.map(a => <article key={a.id} className="assignment" data-testid="assignment">
      <h3>{a.title}</h3><p className="muted">Hạn nộp {vn(a.dueAt)} · {a.description}</p>
      {a.mine && <p>Đã nộp lúc {vn(a.mine.submittedAt)} · <PlagiarismBadge status={a.mine.plagiarismStatus} similarity={a.mine.similarity} /></p>}
      <textarea rows={3} style={{ width: '100%' }} placeholder="Nhập bài làm…" value={drafts[a.id] ?? ''} onChange={e => setDrafts(d => ({ ...d, [a.id]: e.target.value }))} />
      <button className="primary" disabled={!drafts[a.id]?.trim()} onClick={() => submit(a.id)}>{a.mine ? 'Nộp lại' : 'Nộp bài'}</button>
    </article>)}
  </section>
}
