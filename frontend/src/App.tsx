import { FormEvent, useCallback, useEffect, useState } from 'react'
import AcademicCatalog from './AcademicCatalog'

type Student = { id: string; studentNumber: string; fullName: string }
type Course = { id: string; code: string; title: string }
type Session = { token: string; tenant: string; role: string }
type Section = 'dashboard' | 'students' | 'courses' | 'lecturers' | 'semesters'

async function api<T>(session: Session, path: string, init: RequestInit = {}): Promise<T> {
  const response = await fetch(`/api${path}`, {
    ...init,
    headers: {
      'Content-Type': 'application/json',
      'X-Tenant-Slug': session.tenant,
      Authorization: `Bearer ${session.token}`,
      ...init.headers,
    },
  })
  if (!response.ok) {
    if (response.status === 401) throw new Error('Phiên đăng nhập đã hết hạn. Vui lòng đăng nhập lại.')
    if (response.status === 403) throw new Error('Bạn không có quyền truy cập dữ liệu của trường này.')
    if (response.status === 409) throw new Error('Mã đã tồn tại trong trường này.')
    throw new Error(`Yêu cầu thất bại (HTTP ${response.status}).`)
  }
  return response.status === 204 ? undefined as T : response.json() as Promise<T>
}

function App() {
  const [session, setSession] = useState<Session | null>(null)
  const [tenant, setTenant] = useState('a')
  const [email, setEmail] = useState('')
  const [password, setPassword] = useState('')
  const [section, setSection] = useState<Section>('dashboard')
  const [students, setStudents] = useState<Student[]>([])
  const [courses, setCourses] = useState<Course[]>([])
  const [studentNumber, setStudentNumber] = useState('')
  const [studentName, setStudentName] = useState('')
  const [courseCode, setCourseCode] = useState('')
  const [courseTitle, setCourseTitle] = useState('')
  const [editingStudent, setEditingStudent] = useState<string | null>(null)
  const [editingCourse, setEditingCourse] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  const [notice, setNotice] = useState('')

  const reload = useCallback(async (active: Session) => {
    const [studentData, courseData] = await Promise.all([
      api<Student[]>(active, '/students/'), api<Course[]>(active, '/courses/'),
    ])
    setStudents(studentData)
    setCourses(courseData)
  }, [])

  useEffect(() => {
    if (!session) return
    let cancelled = false
    setBusy(true)
    reload(session).catch((e: Error) => { if (!cancelled) setError(e.message) })
      .finally(() => { if (!cancelled) setBusy(false) })
    return () => { cancelled = true }
  }, [session, reload])

  async function login(event: FormEvent) {
    event.preventDefault()
    setBusy(true); setError('')
    try {
      const response = await fetch('/api/auth/login', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json', 'X-Tenant-Slug': tenant },
        body: JSON.stringify({ email, password }),
      })
      if (!response.ok) throw new Error(response.status === 401 ? 'Email hoặc mật khẩu không đúng.' : `Đăng nhập thất bại (HTTP ${response.status}).`)
      const data: { access_token: string; role: string } = await response.json()
      if (!['TenantAdmin', 'Registrar'].includes(data.role)) throw new Error('Vai trò này chưa được cấp quyền quản lý học vụ.')
      setPassword('')
      setSession({ token: data.access_token, tenant, role: data.role })
    } catch (e) { setError((e as Error).message) }
    finally { setBusy(false) }
  }

  async function saveStudent(event: FormEvent) {
    event.preventDefault()
    if (!session) return
    setBusy(true); setError(''); setNotice('')
    try {
      await api(session, editingStudent ? `/students/${editingStudent}` : '/students/', {
        method: editingStudent ? 'PUT' : 'POST',
        body: JSON.stringify({ studentNumber, fullName: studentName }),
      })
      setStudentNumber(''); setStudentName(''); setEditingStudent(null)
      await reload(session)
      setNotice('Đã lưu sinh viên.')
    } catch (e) { setError((e as Error).message) }
    finally { setBusy(false) }
  }

  async function removeStudent(id: string) {
    if (!session || !confirm('Xóa sinh viên này?')) return
    setBusy(true); setError(''); setNotice('')
    try {
      await api(session, `/students/${id}`, { method: 'DELETE' })
      await reload(session)
      setNotice('Đã xóa sinh viên.')
    } catch (e) { setError((e as Error).message) }
    finally { setBusy(false) }
  }

  async function saveCourse(event: FormEvent) {
    event.preventDefault()
    if (!session) return
    setBusy(true); setError(''); setNotice('')
    try {
      await api(session, editingCourse ? `/courses/${editingCourse}` : '/courses/', { method: editingCourse ? 'PUT' : 'POST', body: JSON.stringify({ code: courseCode, title: courseTitle }) })
      setCourseCode(''); setCourseTitle(''); setEditingCourse(null)
      await reload(session)
      setNotice('Đã lưu học phần.')
    } catch (e) { setError((e as Error).message) }
    finally { setBusy(false) }
  }

  async function removeCourse(id: string) {
    if (!session || !confirm('Xóa học phần này?')) return
    setBusy(true); setError(''); setNotice('')
    try {
      await api(session, `/courses/${id}`, { method: 'DELETE' })
      await reload(session)
      setNotice('Đã xóa học phần.')
    } catch (e) { setError((e as Error).message) }
    finally { setBusy(false) }
  }

  if (!session) return <main className="login-shell">
    <div className="brand"><span className="brand-mark">E</span><span>EduCore</span></div>
    <section className="login-card">
      <p className="eyebrow">HỆ THỐNG QUẢN LÝ HỌC VỤ</p>
      <h1>Chào mừng trở lại</h1>
      <p className="muted">Đăng nhập để quản lý dữ liệu của trường.</p>
      <form onSubmit={login}>
        <label>Trường
          <select value={tenant} onChange={e => setTenant(e.target.value)}><option value="a">Tenant A</option><option value="b">Tenant B</option></select>
        </label>
        <label>Email<input type="email" required autoComplete="username" value={email} onChange={e => setEmail(e.target.value)} /></label>
        <label>Mật khẩu<input type="password" required autoComplete="current-password" value={password} onChange={e => setPassword(e.target.value)} /></label>
        {error && <p className="message error" role="alert">{error}</p>}
        <button className="primary" disabled={busy}>{busy ? 'Đang đăng nhập…' : 'Đăng nhập'}</button>
      </form>
    </section>
  </main>

  return <div className="app-shell">
    <aside className="sidebar">
      <div className="brand"><span className="brand-mark">E</span><span>EduCore</span></div>
      <p className="tenant-label">{session.tenant.toUpperCase()}</p>
      <nav aria-label="Điều hướng chính">
        {([['dashboard', 'Tổng quan'], ['students', 'Sinh viên'], ['lecturers', 'Giảng viên'], ['courses', 'Học phần'], ['semesters', 'Học kỳ']] as const).map(([key, label]) =>
          <button key={key} className={section === key ? 'nav active' : 'nav'} onClick={() => { setSection(key); setError(''); setNotice('') }}>{label}</button>)}
      </nav>
      <div className="sidebar-footer"><span>{email}<small>{session.role}</small></span><button onClick={() => { setSession(null); setStudents([]); setCourses([]) }}>Đăng xuất</button></div>
    </aside>
    <main className="content">
      <header><div><p className="eyebrow">{session.tenant.toUpperCase()} / QUẢN LÝ HỌC VỤ</p><h1>{({ dashboard: 'Tổng quan', students: 'Sinh viên', lecturers: 'Giảng viên', courses: 'Học phần', semesters: 'Học kỳ' } as Record<Section, string>)[section]}</h1></div><button className="secondary" disabled={busy} onClick={() => reload(session).catch((e: Error) => setError(e.message))}>Làm mới</button></header>
      {busy && <p className="message" role="status">Đang xử lý…</p>}
      {error && <p className="message error" role="alert">{error}</p>}
      {notice && <p className="message success" role="status">{notice}</p>}
      {section === 'dashboard' && <div className="stats"><article><p>Sinh viên</p><strong>{students.length}</strong><span>Trong danh sách hiện tại</span></article><article><p>Học phần</p><strong>{courses.length}</strong><span>Trong danh sách hiện tại</span></article></div>}
      {section === 'students' && <div className="stack">
        <section className="panel"><h2>{editingStudent ? 'Sửa sinh viên' : 'Thêm sinh viên'}</h2><form className="inline-form" onSubmit={saveStudent}>
          <label>Mã sinh viên<input required maxLength={64} value={studentNumber} onChange={e => setStudentNumber(e.target.value)} /></label>
          <label>Họ và tên<input required maxLength={200} value={studentName} onChange={e => setStudentName(e.target.value)} /></label>
          <button className="primary" disabled={busy}>Lưu</button>{editingStudent && <button className="secondary" type="button" onClick={() => { setEditingStudent(null); setStudentNumber(''); setStudentName('') }}>Hủy</button>}
        </form></section>
        <section className="panel"><h2>Danh sách sinh viên <span className="count">{students.length}</span></h2><div className="table-wrap"><table><thead><tr><th>Mã sinh viên</th><th>Họ và tên</th><th>Thao tác</th></tr></thead><tbody>{students.map(student => <tr key={student.id}><td>{student.studentNumber}</td><td>{student.fullName}</td><td><button className="text-button" onClick={() => { setEditingStudent(student.id); setStudentNumber(student.studentNumber); setStudentName(student.fullName) }}>Sửa</button><button className="text-button danger" disabled={busy} onClick={() => removeStudent(student.id)}>Xóa</button></td></tr>)}</tbody></table>{students.length === 0 && <p className="empty">Chưa có sinh viên.</p>}</div></section>
      </div>}
      {section === 'courses' && <div className="stack">
        <section className="panel"><h2>{editingCourse ? 'Sửa học phần' : 'Thêm học phần'}</h2><form className="inline-form" onSubmit={saveCourse}>
          <label>Mã học phần<input required maxLength={64} value={courseCode} onChange={e => setCourseCode(e.target.value)} /></label>
          <label>Tên học phần<input required maxLength={200} value={courseTitle} onChange={e => setCourseTitle(e.target.value)} /></label>
          <button className="primary" disabled={busy}>Lưu</button>{editingCourse && <button className="secondary" type="button" onClick={() => { setEditingCourse(null); setCourseCode(''); setCourseTitle('') }}>Hủy</button>}
        </form></section>
        <section className="panel"><h2>Danh sách học phần <span className="count">{courses.length}</span></h2><div className="table-wrap"><table><thead><tr><th>Mã</th><th>Tên học phần</th><th>Thao tác</th></tr></thead><tbody>{courses.map(course => <tr key={course.id}><td>{course.code}</td><td>{course.title}</td><td><button className="text-button" onClick={() => { setEditingCourse(course.id); setCourseCode(course.code); setCourseTitle(course.title) }}>Sửa</button><button className="text-button danger" disabled={busy} onClick={() => removeCourse(course.id)}>Xóa</button></td></tr>)}</tbody></table>{courses.length === 0 && <p className="empty">Chưa có học phần.</p>}</div></section>
      </div>}
      {(section === 'lecturers' || section === 'semesters') && <AcademicCatalog session={session} kind={section} />}
    </main>
  </div>
}

export default App
