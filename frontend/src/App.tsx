import { FormEvent, useCallback, useEffect, useState } from 'react'
import AcademicCatalog from './AcademicCatalog'
import { ClassesPage, ExamsPage, GradebookPage, RiskPage, StudentHome } from './LearningPages'
import LiveDashboard from './LiveDashboard'
import { StudentAttendance } from './Attendance'
import AdminHeader from './AdminHeader'
import AuditLog from './AuditLog'
import { GradingPanel, IsolationCheck, PluginPanel } from './AdminTools'
import { apiJson, TOAST_EVENT, UNAUTHORIZED_EVENT } from './http'

type Student = { id: string; studentNumber: string; fullName: string }
type Course = { id: string; code: string; title: string }
type Session = { token: string; tenant: string; role: string; tenantId: string; studentId: string | null }
type SavedStudentSession = { session: Session; email: string; expiresAt: number }
type Section = 'dashboard' | 'students' | 'courses' | 'lecturers' | 'semesters' | 'classes' | 'exams' | 'gradebook' | 'risk' | 'grading' | 'plugins' | 'audit'
const sectionTitles: Record<Section, string> = {
  dashboard: 'Tổng quan', students: 'Sinh viên', lecturers: 'Giảng viên', courses: 'Học phần', semesters: 'Học kỳ',
  classes: 'Lớp học phần', exams: 'Bài thi', gradebook: 'Bảng điểm', risk: 'Cảnh báo',
  grading: 'Công thức điểm', plugins: 'Plugin', audit: 'Nhật ký thao tác',
}

const api = apiJson

function App() {
  useEffect(() => {
    if ('serviceWorker' in navigator) navigator.serviceWorker.register('/sw.js').catch(() => {})
  }, [])
  const savedStudent = (() => {
    try {
      const value = sessionStorage.getItem('educore:student-session')
      const parsed: SavedStudentSession | null = value ? JSON.parse(value) : null
      return parsed && parsed.expiresAt > Date.now() && parsed.session.role === 'Student' && parsed.session.tenantId && parsed.session.studentId ? parsed : null
    } catch { return null }
  })()
  const [session, setSession] = useState<Session | null>(() => savedStudent?.session ?? null)
  const [tenant, setTenant] = useState('a')
  const [email, setEmail] = useState(() => savedStudent?.email ?? '')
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
  const [toasts, setToasts] = useState<{ id: number; text: string }[]>([])

  const logout = useCallback((reason = '') => {
    sessionStorage.removeItem('educore:student-session')
    setSession(null); setStudents([]); setCourses([]); setSection('dashboard'); setNotice('')
    setError(reason)
  }, [])

  useEffect(() => {
    const onUnauthorized = (event: Event) => logout((event as CustomEvent<string>).detail)
    const onToast = (event: Event) => {
      const id = Date.now() + Math.random()
      setToasts(list => [...list.slice(-3), { id, text: (event as CustomEvent<string>).detail }])
      window.setTimeout(() => setToasts(list => list.filter(x => x.id !== id)), 4000)
    }
    window.addEventListener(UNAUTHORIZED_EVENT, onUnauthorized)
    window.addEventListener(TOAST_EVENT, onToast)
    return () => { window.removeEventListener(UNAUTHORIZED_EVENT, onUnauthorized); window.removeEventListener(TOAST_EVENT, onToast) }
  }, [logout])

  useEffect(() => {
    if (session?.role !== 'Student') return
    const expire = () => {
      try {
        const raw = sessionStorage.getItem('educore:student-session')
        const saved: SavedStudentSession | null = raw ? JSON.parse(raw) : null
        if (saved?.session.token === session.token && saved.expiresAt > Date.now()) return
      } catch { /* An invalid session must be discarded. */ }
      sessionStorage.removeItem('educore:student-session')
      setSession(null)
    }
    const timer = window.setInterval(expire, 15000)
    return () => window.clearInterval(timer)
  }, [session])

  const reload = useCallback(async (active: Session) => {
    const [studentData, courseData] = await Promise.all([
      api<Student[]>(active, '/students/'), api<Course[]>(active, '/courses/'),
    ])
    setStudents(studentData)
    setCourses(courseData)
  }, [])

  useEffect(() => {
    if (!session || session.role === 'Student' || session.role === 'Lecturer') return
    let cancelled = false
    setBusy(true)
    reload(session).catch((e: Error) => { if (!cancelled) setError(e.message) })
      .finally(() => { if (!cancelled) setBusy(false) })
    return () => { cancelled = true }
  }, [session, reload])

  type LoginResult = { access_token: string; role: string; expires_in: number; tenantId: string; studentId: string | null; email?: string }
  const completeLogin = useCallback((data: LoginResult, loginTenant: string, loginEmail: string) => {
    if (!['TenantAdmin', 'Registrar', 'Lecturer', 'Student'].includes(data.role)) throw new Error('Vai trò chưa được hỗ trợ.')
    if (data.role === 'Student' && !data.studentId) throw new Error('Tài khoản sinh viên chưa được liên kết hồ sơ.')
    const active = { token: data.access_token, tenant: loginTenant, role: data.role, tenantId: data.tenantId, studentId: data.studentId }
    if (data.role === 'Student') sessionStorage.setItem('educore:student-session', JSON.stringify({ session: active, email: loginEmail, expiresAt: Date.now() + data.expires_in * 1000 }))
    else sessionStorage.removeItem('educore:student-session')
    setTenant(loginTenant); setEmail(loginEmail)
    setSection(data.role === 'Lecturer' ? 'classes' : 'dashboard')
    setSession(active)
  }, [])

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
      const data: LoginResult = await response.json()
      setPassword('')
      completeLogin(data, tenant, email)
    } catch (e) { setError((e as Error).message) }
    finally { setBusy(false) }
  }

  // OIDC (implicit, id_token) against the school's own IdP. The tenant comes from the login form; the API checks that the
  // token's issuer and client belong to that tenant, so an IdP-A token cannot sign in to school B.
  async function ssoLogin() {
    setBusy(true); setError('')
    try {
      const response = await fetch('/api/auth/sso/config', { headers: { 'X-Tenant-Slug': tenant } })
      if (!response.ok) throw new Error(`Không lấy được cấu hình SSO (HTTP ${response.status}).`)
      const config: { enabled: boolean; authorizeUrl?: string; clientId?: string } = await response.json()
      if (!config.enabled || !config.authorizeUrl || !config.clientId) throw new Error('Trường này chưa cấu hình đăng nhập SSO.')
      const random = () => Array.from(crypto.getRandomValues(new Uint8Array(16)), b => b.toString(16).padStart(2, '0')).join('')
      const state = random(), nonce = random()
      sessionStorage.setItem('educore:sso', JSON.stringify({ tenant, state, nonce }))
      const query = new URLSearchParams({ client_id: config.clientId, redirect_uri: `${location.origin}/`, response_type: 'id_token', state, nonce })
      location.assign(`${config.authorizeUrl}?${query}`)
    } catch (e) { setError((e as Error).message); setBusy(false) }
  }

  useEffect(() => {
    if (!location.hash.includes('id_token=')) return
    const params = new URLSearchParams(location.hash.slice(1))
    history.replaceState(null, '', location.pathname)
    const raw = sessionStorage.getItem('educore:sso')
    sessionStorage.removeItem('educore:sso')
    const pending: { tenant: string; state: string; nonce: string } | null = raw ? JSON.parse(raw) : null
    if (!pending || params.get('state') !== pending.state) { setError('Phiên SSO không hợp lệ (state không khớp).'); return }
    setBusy(true)
    fetch('/api/auth/sso/callback', {
      method: 'POST', headers: { 'Content-Type': 'application/json', 'X-Tenant-Slug': pending.tenant },
      body: JSON.stringify({ idToken: params.get('id_token'), nonce: pending.nonce }),
    }).then(async response => {
      if (!response.ok) throw new Error(response.status === 401 ? 'Tài khoản trường không được chấp nhận cho trường này.' : `Đăng nhập SSO thất bại (HTTP ${response.status}).`)
      const data: LoginResult = await response.json()
      completeLogin(data, pending.tenant, data.email ?? '')
    }).catch((e: Error) => setError(e.message)).finally(() => setBusy(false))
  }, [completeLogin])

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
          <input required value={tenant} onChange={e => setTenant(e.target.value.toLowerCase())} placeholder="Mã trường" />
        </label>
        <label>Email<input type="email" required autoComplete="username" value={email} onChange={e => setEmail(e.target.value)} /></label>
        <label>Mật khẩu<input type="password" required autoComplete="current-password" value={password} onChange={e => setPassword(e.target.value)} /></label>
        {error && <p className="message error" role="alert">{error}</p>}
        <button className="primary" disabled={busy}>{busy ? 'Đang đăng nhập…' : 'Đăng nhập'}</button>
      </form>
      <div className="sso-divider"><span>hoặc</span></div>
      <button type="button" className="secondary sso-button" disabled={busy || !tenant} onClick={ssoLogin}>Đăng nhập bằng tài khoản trường</button>
    </section>
  </main>

  if (session.role === 'Student') return <StudentHome session={session} email={email} onLogout={() => logout()}
    extraTabs={[{ key: 'attendance', label: 'Điểm danh', render: () => <StudentAttendance session={session} /> }]} />

  const isAdmin = session.role === 'TenantAdmin'
  const nav: Section[] = session.role === 'Lecturer' ? ['classes', 'exams', 'gradebook', 'risk']
    : ['dashboard', 'students', 'lecturers', 'courses', 'semesters', 'classes', ...(isAdmin ? ['exams'] as Section[] : []), 'gradebook', 'risk', 'grading', ...(isAdmin ? ['plugins', 'audit'] as Section[] : [])]

  return <div className="app-shell">
    <aside className="sidebar">
      <div className="brand"><span className="brand-mark">E</span><span>EduCore</span></div>
      <p className="tenant-label">{session.tenant.toUpperCase()}</p>
      <nav aria-label="Điều hướng chính">
        {nav.map(key =>
          <button key={key} className={section === key ? 'nav active' : 'nav'} onClick={() => { setSection(key); setError(''); setNotice('') }}>{sectionTitles[key]}</button>)}
      </nav>
      <div className="sidebar-footer"><span>{email}<small>{session.role}</small></span></div>
    </aside>
    <main className="content">
      <AdminHeader session={session} onLogout={() => logout()} />
      <div className="toasts" aria-live="polite">{toasts.map(t => <div key={t.id} className="toast" role="status">{t.text}</div>)}</div>
      <header><div><p className="eyebrow">{session.tenant.toUpperCase()} / QUẢN LÝ HỌC VỤ</p><h1>{sectionTitles[section]}</h1></div>{session.role !== 'Lecturer' && <button className="secondary" disabled={busy} onClick={() => reload(session).catch((e: Error) => setError(e.message))}>Làm mới</button>}</header>
      {busy && <p className="message" role="status">Đang xử lý…</p>}
      {error && <p className="message error" role="alert">{error}</p>}
      {notice && <p className="message success" role="status">{notice}</p>}
      {section === 'dashboard' && isAdmin && <IsolationCheck session={session} />}
      {section === 'grading' && <GradingPanel session={session} />}
      {section === 'plugins' && isAdmin && <PluginPanel session={session} />}
      {section === 'audit' && isAdmin && <AuditLog session={session} />}
      {section === 'dashboard' && (isAdmin ? <LiveDashboard session={session} /> : <div className="stats"><article><p>Sinh viên</p><strong>{students.length}</strong><span>Trong danh sách hiện tại</span></article><article><p>Học phần</p><strong>{courses.length}</strong><span>Trong danh sách hiện tại</span></article></div>)}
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
      {section === 'classes' && <ClassesPage session={session} role={session.role} />}
      {section === 'exams' && <ExamsPage session={session} />}
      {section === 'gradebook' && <GradebookPage session={session} role={session.role} />}
      {section === 'risk' && <RiskPage session={session} role={session.role} />}
    </main>
  </div>
}

export default App
