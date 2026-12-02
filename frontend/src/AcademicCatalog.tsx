import { FormEvent, useCallback, useEffect, useState } from 'react'

type Session = { token: string; tenant: string; role: string }
type Lecturer = { id: string; employeeNumber: string; fullName: string; email: string }
type Semester = { id: string; code: string; name: string; startsOn: string; endsOn: string }

export default function AcademicCatalog({ session, kind }: { session: Session; kind: 'lecturers' | 'semesters' }) {
  const [items, setItems] = useState<(Lecturer | Semester)[]>([])
  const [id, setId] = useState<string | null>(null)
  const [field1, setField1] = useState('')
  const [field2, setField2] = useState('')
  const [field3, setField3] = useState('')
  const [field4, setField4] = useState('')
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  const [notice, setNotice] = useState('')
  const lecturerMode = kind === 'lecturers'
  const title = lecturerMode ? 'giảng viên' : 'học kỳ'

  const request = useCallback(async (path: string, init: RequestInit = {}) => {
    const response = await fetch(`/api/${kind}${path}`, {
      ...init,
      headers: { 'Content-Type': 'application/json', 'X-Tenant-Slug': session.tenant,
        Authorization: `Bearer ${session.token}`, ...init.headers },
    })
    if (!response.ok) throw new Error(`Yêu cầu thất bại (HTTP ${response.status}).`)
    return response.status === 204 ? undefined : response.json()
  }, [kind, session])

  const reload = useCallback(async () => setItems(await request('/')), [request])
  useEffect(() => {
    let cancelled = false
    setBusy(true); setError(''); setItems([]); setId(null)
    reload().catch((e: Error) => { if (!cancelled) setError(e.message) })
      .finally(() => { if (!cancelled) setBusy(false) })
    return () => { cancelled = true }
  }, [reload])

  function reset() { setId(null); setField1(''); setField2(''); setField3(''); setField4('') }
  async function save(event: FormEvent) {
    event.preventDefault(); setBusy(true); setError(''); setNotice('')
    try {
      const body = lecturerMode
        ? { employeeNumber: field1, fullName: field2, email: field3 }
        : { code: field1, name: field2, startsOn: field3, endsOn: field4 }
      await request(id ? `/${id}` : '/', { method: id ? 'PUT' : 'POST', body: JSON.stringify(body) })
      reset(); await reload(); setNotice(`Đã lưu ${title}.`)
    } catch (e) { setError((e as Error).message) }
    finally { setBusy(false) }
  }
  async function remove(itemId: string) {
    if (!confirm(`Xóa ${title} này?`)) return
    setBusy(true); setError(''); setNotice('')
    try { await request(`/${itemId}`, { method: 'DELETE' }); await reload(); setNotice(`Đã xóa ${title}.`) }
    catch (e) { setError((e as Error).message) }
    finally { setBusy(false) }
  }
  function edit(item: Lecturer | Semester) {
    setId(item.id)
    if ('employeeNumber' in item) {
      setField1(item.employeeNumber); setField2(item.fullName); setField3(item.email); setField4('')
    } else {
      setField1(item.code); setField2(item.name); setField3(item.startsOn); setField4(item.endsOn)
    }
  }

  return <div className="stack">
    {busy && <p className="message" role="status">Đang xử lý…</p>}
    {error && <p className="message error" role="alert">{error}</p>}
    {notice && <p className="message success" role="status">{notice}</p>}
    <section className="panel"><h2>{id ? 'Sửa' : 'Thêm'} {title}</h2><form className="inline-form" onSubmit={save}>
      <label>{lecturerMode ? 'Mã giảng viên' : 'Mã học kỳ'}<input required maxLength={64} value={field1} onChange={e => setField1(e.target.value)} /></label>
      <label>{lecturerMode ? 'Họ và tên' : 'Tên học kỳ'}<input required maxLength={200} value={field2} onChange={e => setField2(e.target.value)} /></label>
      <label>{lecturerMode ? 'Email' : 'Ngày bắt đầu'}<input required type={lecturerMode ? 'email' : 'date'} value={field3} onChange={e => setField3(e.target.value)} /></label>
      {!lecturerMode && <label>Ngày kết thúc<input required type="date" min={field3} value={field4} onChange={e => setField4(e.target.value)} /></label>}
      <button className="primary" disabled={busy}>Lưu</button>{id && <button type="button" className="secondary" onClick={reset}>Hủy</button>}
    </form></section>
    <section className="panel"><h2>Danh sách {title} <span className="count">{items.length}</span></h2><div className="table-wrap"><table><thead><tr><th>Mã</th><th>{lecturerMode ? 'Họ và tên' : 'Tên học kỳ'}</th><th>{lecturerMode ? 'Email' : 'Thời gian'}</th><th>Thao tác</th></tr></thead><tbody>{items.map(item =>
      <tr key={item.id}><td>{'employeeNumber' in item ? item.employeeNumber : item.code}</td><td>{'fullName' in item ? item.fullName : item.name}</td><td>{'email' in item ? item.email : `${item.startsOn} – ${item.endsOn}`}</td><td><button className="text-button" onClick={() => edit(item)}>Sửa</button><button className="text-button danger" disabled={busy} onClick={() => remove(item.id)}>Xóa</button></td></tr>
    )}</tbody></table>{items.length === 0 && <p className="empty">Chưa có {title}.</p>}</div></section>
  </div>
}
