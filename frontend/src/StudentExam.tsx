import { FormEvent, useCallback, useEffect, useRef, useState } from 'react'

type Session = { token: string; tenant: string; role: string; tenantId: string; studentId: string | null }
type Option = { key: string; text: string }
type Question = { id: string; prompt: string; options?: Option[]; multiple?: boolean }
type ExamView = {
  attempt: { id: string; status: string; answerRevision: number; answersJson: string }
  exam: { id: string; title: string; closesAt: string }
  questions: Question[]
}
type Draft = { sequence: number; answers: Record<string, string>; idempotencyKey?: string; receiptId?: string }

export default function StudentExam({ session, onLogout, initialAttemptId, embedded }: { session: Session; email: string; onLogout: () => void; initialAttemptId?: string; embedded?: boolean }) {
  const pointerKey = `educore:last-attempt:${session.tenantId}:${session.studentId}`
  const initialPointer = (() => {
    try { return JSON.parse(localStorage.getItem(pointerKey) || 'null') as { examId: string; attemptId: string } | null }
    catch { return null }
  })()
  const [attemptId, setAttemptId] = useState(() => initialAttemptId || initialPointer?.attemptId || '')
  const [view, setView] = useState<ExamView | null>(null)
  const [draft, setDraft] = useState<Draft>({ sequence: 0, answers: {} })
  const [synced, setSynced] = useState(0)
  const [status, setStatus] = useState('')
  const [error, setError] = useState('')
  const [busy, setBusy] = useState(false)
  const [serverClosed, setServerClosed] = useState(false)
  const [examId, setExamId] = useState(() => initialAttemptId && initialAttemptId !== initialPointer?.attemptId ? '' : initialPointer?.examId || '')
  const key = `educore:exam:${session.tenantId}:${session.studentId}:${examId}:${attemptId}`
  const viewKey = `${key}:view`
  const headers = { 'Content-Type': 'application/json', 'X-Tenant-Slug': session.tenant, Authorization: `Bearer ${session.token}` }

  const persist = useCallback((next: Draft) => {
    try {
      localStorage.setItem(key, JSON.stringify(next))
      setDraft(next)
      setError('')
      return true
    } catch {
      setError('Không thể lưu bản nháp trên thiết bị (bộ nhớ đầy hoặc bị chặn). Hãy giải phóng bộ nhớ rồi thử lại; thay đổi này chưa được lưu.')
      setStatus('Bản nháp mới chưa được lưu trên thiết bị.')
      return false
    }
  }, [key])

  useEffect(() => {
    if (!attemptId || !examId) return
    try {
      const cachedView = localStorage.getItem(viewKey)
      const cachedDraft = localStorage.getItem(key)
      if (cachedView && cachedDraft && (JSON.parse(cachedView) as ExamView).attempt.id === attemptId && (JSON.parse(cachedView) as ExamView).exam.id === examId) {
        setView(JSON.parse(cachedView) as ExamView)
        setDraft(JSON.parse(cachedDraft) as Draft)
        setStatus('Đã khôi phục bài thi trên thiết bị; đang chờ kết nối để xác nhận bản máy chủ.')
      }
    } catch { setError('Không thể đọc bản lưu trên thiết bị.') }
  }, [attemptId, examId, key, viewKey])

  async function openAttempt(event: FormEvent) {
    event.preventDefault()
    await loadAttempt()
  }

  useEffect(() => {
    if (initialAttemptId) void loadAttempt()
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [initialAttemptId])

  async function loadAttempt() {
    setBusy(true); setError('')
    try {
      const response = await fetch(`/api/exam-attempts/${attemptId}`, { headers })
      if (!response.ok) throw new Error(`Không thể tải bài thi (HTTP ${response.status}).`)
      const data: ExamView = await response.json()
      const actualKey = `educore:exam:${session.tenantId}:${session.studentId}:${data.exam.id}:${attemptId}`
      localStorage.setItem(`${actualKey}:view`, JSON.stringify(data))
      localStorage.setItem(pointerKey, JSON.stringify({ examId: data.exam.id, attemptId }))
      setExamId(data.exam.id)
      setServerClosed(data.attempt.status !== 'Open')
      const remote: Draft = { sequence: data.attempt.answerRevision, answers: JSON.parse(data.attempt.answersJson) }
      const saved = localStorage.getItem(actualKey)
      const local: Draft | null = saved ? JSON.parse(saved) : null
      const chosen = local && local.sequence > remote.sequence ? local : { ...remote, idempotencyKey: local?.idempotencyKey, receiptId: local?.receiptId }
      localStorage.setItem(actualKey, JSON.stringify(chosen))
      setDraft(chosen)
      setSynced(remote.sequence)
      setView(data)
      setStatus(local && local.sequence > remote.sequence ? 'Đã khôi phục câu trả lời trên thiết bị; đang chờ đồng bộ.' : 'Đã tải câu trả lời từ máy chủ.')
    } catch (e) {
      const cachedView = examId ? localStorage.getItem(viewKey) : null
      const cachedDraft = examId ? localStorage.getItem(key) : null
      if (cachedView && cachedDraft && (JSON.parse(cachedView) as ExamView).attempt.id === attemptId && (JSON.parse(cachedView) as ExamView).exam.id === examId) {
        setView(JSON.parse(cachedView) as ExamView)
        setDraft(JSON.parse(cachedDraft) as Draft)
        setStatus('Đang dùng bản lưu trên thiết bị; sẽ đồng bộ khi có kết nối.')
      } else setError((e as Error).message)
    }
    finally { setBusy(false) }
  }

  const saveServer = useCallback(async () => {
    if (!view || draft.sequence <= synced || view.attempt.status !== 'Open' || serverClosed) return
    const response = await fetch(`/api/exam-attempts/${view.attempt.id}/answers`, {
      method: 'PUT', headers,
      body: JSON.stringify({ sequence: draft.sequence, answers: draft.answers }),
    })
    if (response.status === 409) {
      setServerClosed(true)
      throw new Error('Máy chủ đã đóng lượt thi; bản nháp còn trên thiết bị nhưng không thể nộp muộn.')
    }
    if (!response.ok) throw new Error(`Đồng bộ thất bại (HTTP ${response.status}).`)
    const result: { sequence: number; applied: boolean } = await response.json()
    if (result.sequence > draft.sequence) {
      setStatus('Máy chủ có bản trả lời mới hơn. Vui lòng mở lại bài thi để kiểm tra trước khi tiếp tục.')
      throw new Error('Máy chủ có bản trả lời mới hơn; chưa gửi bản cũ.')
    }
    if (!result.applied) {
      const current = await fetch(`/api/exam-attempts/${view.attempt.id}`, { headers })
      if (!current.ok) throw new Error('Không thể xác nhận câu trả lời đã lưu trên máy chủ.')
      const server: ExamView = await current.json()
      const answers = JSON.parse(server.attempt.answersJson) as Record<string, string>
      const same = Object.keys(answers).length === Object.keys(draft.answers).length &&
        Object.entries(draft.answers).every(([id, answer]) => answers[id] === answer)
      if (!same) throw new Error('Bản trả lời trên máy chủ khác bản nháp; hãy mở lại bài thi để kiểm tra.')
    }
    setSynced(current => Math.max(current, result.sequence))
    setStatus('Đã đồng bộ câu trả lời lên máy chủ.')
  }, [view, draft, synced, serverClosed, session.token, session.tenant])

  // Server sync runs on a fixed 5 s tick that is NOT reset by new answers (a student answering every few seconds must
  // still be synced: worst-case server lag <= 5 s + request time, well under the 15 s target). The latest saveServer
  // is read through a ref; a single request is in flight at a time.
  const saveRef = useRef(saveServer)
  useEffect(() => { saveRef.current = saveServer }, [saveServer])
  const inFlight = useRef(false)
  const attemptKey = view?.attempt.id
  useEffect(() => {
    if (!attemptKey || serverClosed) return
    const tick = () => {
      if (inFlight.current) return
      inFlight.current = true
      saveRef.current().catch((e: Error) => setStatus(
        e.message.includes('Máy chủ') || e.message.includes('Bản trả lời')
          ? e.message : 'Mất kết nối; câu trả lời vẫn lưu trên thiết bị và sẽ thử lại.'))
        .finally(() => { inFlight.current = false })
    }
    const timer = setInterval(tick, 5000)
    window.addEventListener('online', tick)
    return () => { clearInterval(timer); window.removeEventListener('online', tick) }
  }, [attemptKey, serverClosed])

  useEffect(() => {
    if (!view || !draft.receiptId) return
    const timer = setInterval(async () => {
      try {
        const response = await fetch(`/api/exam-attempts/receipts/${draft.receiptId}`, { headers })
        if (response.ok) {
          const receipt: { status: string } = await response.json()
          setStatus(receipt.status === 'Processed' ? 'Bài thi đã được xử lý.' : 'Máy chủ đã xác nhận nhận bài; đang xử lý.')
        }
      } catch { setStatus('Đang kết nối lại để kiểm tra biên nhận.') }
    }, 2000)
    return () => clearInterval(timer)
  }, [view, draft.receiptId, session.token, session.tenant])

  function changeAnswer(id: string, value: string) {
    if (persist({ ...draft, sequence: draft.sequence + 1, answers: { ...draft.answers, [id]: value } }))
      setStatus('Đã lưu trên thiết bị; đang chờ đồng bộ.')
  }

  // Ambiguous ACK handling: the same Idempotency-Key is reused for every retry. After a timeout, network error, 429 or
  // 5xx the client first asks the server whether that key already committed; the server returns the original receipt.
  async function lookupByKey(idempotencyKey: string): Promise<{ id: string; status: string } | null> {
    const response = await fetch(`/api/receipts/by-key/${idempotencyKey}`, { headers, cache: 'no-store' })
    if (response.status === 404) return null
    if (!response.ok) throw new Error(`Không tra được biên nhận (HTTP ${response.status}).`)
    return response.json()
  }

  async function submit() {
    if (!view) return
    const idempotencyKey = draft.idempotencyKey || crypto.randomUUID()
    const next = { ...draft, idempotencyKey }
    if (!persist(next)) return
    setBusy(true); setError('')
    try {
      await saveServer()
      let receipt: { id: string; status: string } | null = null
      for (let attempt = 1; attempt <= 6 && !receipt; attempt++) {
        let retryAfterMs = Math.min(8000, 500 * 2 ** (attempt - 1))
        try {
          const response = await fetch(`/api/exam-attempts/${view.attempt.id}/submit`, {
            method: 'POST', headers: { ...headers, 'Idempotency-Key': idempotencyKey },
            body: JSON.stringify({ idempotencyKey, answers: next.answers }), signal: AbortSignal.timeout(15000),
          })
          if (response.ok) { receipt = await response.json(); break }
          if (response.status !== 429 && response.status < 500) throw new Error(`Chưa xác nhận nộp bài (HTTP ${response.status}).`)
          const header = Number(response.headers.get('Retry-After'))
          if (header > 0) retryAfterMs = header * 1000
          setStatus(`Máy chủ đang bận (HTTP ${response.status}); kiểm tra biên nhận rồi thử lại với cùng mã…`)
        } catch (e) {
          if (e instanceof Error && e.message.startsWith('Chưa xác nhận')) throw e
          setStatus('Mất kết nối hoặc hết thời gian chờ khi nộp; đang tra lại biên nhận bằng mã nộp bài…')
        }
        try { receipt = await lookupByKey(idempotencyKey) } catch { /* offline: wait and retry with the same key */ }
        if (!receipt) await new Promise(resolve => setTimeout(resolve, retryAfterMs))
      }
      if (!receipt) throw new Error('Chưa xác nhận được bài nộp. Bản nháp và mã nộp bài vẫn được giữ; bấm Nộp bài để thử lại an toàn.')
      if (persist({ ...next, receiptId: receipt.id }))
        setStatus('Máy chủ đã xác nhận nhận bài; đang xử lý.')
    } catch (e) { setError((e as Error).message) }
    finally { setBusy(false) }
  }

  const closed = view ? serverClosed || Date.now() > Date.parse(view.exam.closesAt) || view.attempt.status !== 'Open' : false
  const toggle = (question: Question, key: string, checked: boolean) => {
    if (!question.multiple) return changeAnswer(question.id, key)
    const current = new Set((draft.answers[question.id] || '').split(',').filter(Boolean))
    if (checked) current.add(key); else current.delete(key)
    changeAnswer(question.id, [...current].sort().join(','))
  }
  return <main className={embedded ? 'exam-embedded' : 'content'} style={embedded ? undefined : { maxWidth: 850, margin: 'auto' }}>
    {!embedded && <header><div><p className="eyebrow">EDUCORE / {session.tenant.toUpperCase()}</p><h1>Bài thi của tôi</h1></div><button className="secondary" onClick={onLogout}>Đăng xuất</button></header>}
    {!embedded && <section className="panel">
      <form className="inline-form" onSubmit={openAttempt}>
        <label>Mã lượt thi<input required value={attemptId} onChange={e => { setAttemptId(e.target.value.trim()); setView(null); setExamId(''); setDraft({ sequence: 0, answers: {} }); setSynced(0); setServerClosed(false) }} placeholder="Nhập mã lượt thi được cấp" /></label>
        <button className="primary" disabled={busy}>Mở bài thi</button>
      </form>
    </section>}
    {error && <p className="message error" role="alert">{error}</p>}
    {status && <p className="message" role="status">{status}</p>}
    {view && <section className="panel">
      <h2>{view.exam.title}</h2><p>Hạn nộp: {new Date(view.exam.closesAt).toLocaleString('vi-VN')}</p>
      <p>Phiên bản trên thiết bị: {draft.sequence}; đã đồng bộ: {synced}</p>
      {view.questions.map((question, index) => question.options && question.options.length > 0
        ? <fieldset key={question.id} className="mcq" data-testid="mcq">
          <legend>Câu {index + 1}. {question.prompt} {question.multiple && <em>(chọn nhiều đáp án)</em>}</legend>
          {question.options.map(option => {
            const selected = (draft.answers[question.id] || '').split(',').includes(option.key)
            return <label key={option.key} className={selected ? 'option selected' : 'option'}>
              <input type={question.multiple ? 'checkbox' : 'radio'} name={question.id} value={option.key} checked={selected}
                disabled={closed || !!draft.receiptId} onChange={e => toggle(question, option.key, e.target.checked)} />
              <strong>{option.key}.</strong> {option.text}</label>
          })}
        </fieldset>
        : <label key={question.id} style={{ display: 'block', marginBottom: 16 }}>
        {question.prompt}<textarea rows={3} disabled={closed || !!draft.receiptId} value={draft.answers[question.id] || ''}
          onChange={e => changeAnswer(question.id, e.target.value)} style={{ display: 'block', width: '100%' }} />
      </label>)}
      <button className="primary" disabled={busy || closed || !!draft.receiptId || !Object.values(draft.answers).some(x => x.trim())} onClick={submit}>
        {busy ? 'Đang gửi…' : 'Nộp bài'}
      </button>
      {draft.receiptId && <p>Mã biên nhận: {draft.receiptId}</p>}
    </section>}
  </main>
}
