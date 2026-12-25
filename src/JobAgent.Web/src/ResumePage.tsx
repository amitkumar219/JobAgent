import { useEffect, useState, type FormEvent } from 'react'
import { api, download, messageOf, type AtsCheck, type DraftText, type JobResume, type TailoredSummary } from './api'

export function ResumePage({ jobId, openJob }: { jobId?: number; openJob: (id?: number) => void }) {
  return jobId === undefined ? <ResumeList openJob={openJob} /> : <JobResumeView key={jobId} jobId={jobId} back={() => openJob()} />
}

function ResumeList({ openJob }: { openJob: (id: number) => void }) {
  const [list, setList] = useState<TailoredSummary[]>()
  const [error, setError] = useState('')
  useEffect(() => {
    api<TailoredSummary[]>('/resumes').then(setList).catch((e) => setError(messageOf(e)))
  }, [])
  return (
    <>
      <h1>Tailored resumes</h1>
      <p className="hint">To start one, open Jobs and choose Tailor resume.</p>
      {error && <p role="alert">{error}</p>}
      {list?.length === 0 && <p>No tailored resumes yet.</p>}
      {list && list.length > 0 && (
        <ul className="card">
          {list.map((r) => (
            <li key={r.jobId} className="row">
              <div>
                <strong>{r.title}</strong>
                <div>{r.company}</div>
                <div className="hint">{r.approved ? 'Approved' : 'Needs your review'} · {new Date(r.createdAt).toLocaleDateString()}</div>
              </div>
              <button aria-label={`Open resume for ${r.title}, ${r.company}`} onClick={() => openJob(r.jobId)}>Open</button>
            </li>
          ))}
        </ul>
      )}
      <KeyCard />
    </>
  )
}

function KeyCard() {
  const [saved, setSaved] = useState<boolean>()
  const [key, setKey] = useState('')
  const [error, setError] = useState('')

  useEffect(() => {
    api<{ saved: boolean }>('/ai-key').then((r) => setSaved(r.saved)).catch((e) => setError(messageOf(e)))
  }, [])

  async function change(method: 'PUT' | 'DELETE') {
    setError('')
    try {
      setSaved((await api<{ saved: boolean }>('/ai-key', method, method === 'PUT' ? { key } : undefined)).saved)
      setKey('')
    } catch (e) {
      setError(messageOf(e))
    }
  }
  function save(event: FormEvent) {
    event.preventDefault()
    void change('PUT')
  }

  return (
    <form className="card" onSubmit={save}>
      <h2>Claude API key</h2>
      <p className="hint">
        Claude writes the drafts. Create a key and add credit at platform.claude.com. The key is kept in Windows
        Credential Manager.
      </p>
      {error && <p role="alert">{error}</p>}
      <p role="status">{saved === undefined ? '' : saved ? 'A key is saved.' : 'No key saved.'}</p>
      <div className="grid">
        <label>
          {saved ? 'Replace key' : 'API key'}
          <input type="password" required autoComplete="off" maxLength={256} value={key} onChange={(e) => setKey(e.target.value)} />
        </label>
      </div>
      <div className="actions">
        <button className="primary">Save key</button>
        {saved && <button type="button" className="danger" onClick={() => change('DELETE')}>Delete key</button>}
      </div>
    </form>
  )
}

function JobResumeView({ jobId, back }: { jobId: number; back: () => void }) {
  const [job, setJob] = useState<JobResume>()
  const [keep, setKeep] = useState<string[]>([])
  const [edited, setEdited] = useState<Record<string, string>>({})
  const [skills, setSkills] = useState('')
  const [busy, setBusy] = useState('')
  const [error, setError] = useState('')

  function show(next: JobResume) {
    setJob(next)
    setEdited(Object.fromEntries((next.tailored ? texts(next) : []).filter((t) => t.edited !== null).map((t) => [t.id, t.edited!])))
    setSkills(next.tailored?.draft.skills.join(', ') ?? '')
    setKeep(next.tailored ? texts(next).filter((t) => t.useOriginal).map((t) => t.id) : [])
  }
  useEffect(() => {
    let active = true
    api<JobResume>(`/jobs/${jobId}/resume`).then((j) => active && show(j)).catch((e) => active && setError(messageOf(e)))
    return () => {
      active = false
    }
  }, [jobId])

  async function run(label: string, work: () => Promise<unknown>) {
    setBusy(label)
    setError('')
    try {
      await work()
    } catch (e) {
      setError(messageOf(e))
    } finally {
      setBusy('')
    }
  }
  const create = () => run('Writing the draft. This can take a minute or two.', async () => show(await api<JobResume>(`/jobs/${jobId}/resume`, 'POST')))
  const approve = (id: number) => run('Saving…', async () => show(await api<JobResume>(`/resumes/${id}/approve`, 'POST', { keepOriginal: keep, edited, skills: skills.split(',') })))
  const edit = (id: string, text: string | null) =>
    setEdited((all) => (text === null ? Object.fromEntries(Object.entries(all).filter(([key]) => key !== id)) : { ...all, [id]: text }))
  const toggle = (id: string) => setKeep((k) => (k.includes(id) ? k.filter((x) => x !== id) : [...k, id]))

  const t = job?.tailored
  const d = t?.draft
  const changed = !!job && !!t && (texts(job).some((x) => x.useOriginal !== keep.includes(x.id) || (x.edited ?? undefined) !== edited[x.id]) || skills !== t.draft.skills.join(', '))
  const needsApproval = !t?.approvedAt || changed
  const shown = d?.requirements.filter((r) => r.evidence).length ?? 0

  return (
    <>
      <button onClick={back}>All resumes</button>
      {job && (
        <>
          <h1 className="spaced">Resume for {job.title}</h1>
          <p>{job.company} · <a href={job.url} target="_blank" rel="noreferrer">Job page</a></p>
        </>
      )}
      {error && <p role="alert">{error}</p>}
      <p role="status">{busy}</p>
      {job && <FreeCheck jobId={jobId} />}
      {job && (
        <section className="card">
          <h2>{t ? 'Write a new draft' : 'Write a draft'}</h2>
          <p className="hint">
            Sends your resume text and this job listing to Claude. Your name, email, phone, links and details such as date
            of birth are taken out first, but please check before the first draft. Expect roughly ₹5 to ₹15 per draft.{t && ' A new draft replaces this one.'}
          </p>
          <button className={t ? undefined : 'primary'} disabled={!!busy} onClick={create}>{t ? 'Write again' : 'Write draft'}</button>
          <SentPreview />
        </section>
      )}
      {t && d && (
        <>
          <section className="card">
            <h2>How you match</h2>
            {t.ats && (
              <p>
                Estimated ATS score: <strong className="score">{t.ats.after}%</strong>
                {t.ats.after !== t.ats.before && ` (${t.ats.before}% with your main resume)`}
              </p>
            )}
            <p>
              Your resume shows <strong>{shown} of {d.requirements.length}</strong> requirements.
              {d.keywordsTotal > 0 && ` Job keywords in the text: ${d.keywordsBefore} of ${d.keywordsTotal} before, ${d.keywordsAfter} now.`}
            </p>
            <p className="hint">Half of the score is requirements your resume shows, half is job keywords in the text. Each company's system scores differently.</p>
            <ul>
              {d.requirements.map((r, i) => (
                <li key={i}>
                  <strong className={r.evidence ? 'score' : 'danger'}>{r.evidence ? 'Shown' : 'Missing'}</strong> {r.text}{!r.mustHave && ' (nice to have)'}
                  {r.evidence && <div className="hint">{r.evidence}</div>}
                </li>
              ))}
            </ul>
            <p className="hint">If you really have something marked missing, add it to your resume and write a new draft.</p>
          </section>

          <section className="card">
            <h2>Review the wording</h2>
            <p className="hint">Made from {t.resumeName}. Check that every line is true. Tick a box to keep your own words, or type a line yourself.</p>
            {d.summary && <><h3>Summary</h3><ul><Wording text={d.summary} keep={keep} toggle={toggle} typed={edited[d.summary.id]} edit={edit} /></ul></>}
            <h3>Skills</h3>
            <textarea rows={2} aria-label="Skills, separated by commas" value={skills} onChange={(e) => setSkills(e.target.value)} />
            {d.sections.map((s, i) => (
              <div key={i}>
                <h3>{s.heading}</h3>
                {s.entries.map((e, j) => (
                  <div key={j}>
                    <strong>{e.title}</strong>
                    {e.details && <div className="hint">{e.details}</div>}
                    <ul>{e.bullets.map((b) => <Wording key={b.id} text={b} keep={keep} toggle={toggle} typed={edited[b.id]} edit={edit} />)}</ul>
                  </div>
                ))}
              </div>
            ))}
          </section>

          {d.leftOut.length > 0 && <Notes title="In your resume but not in this draft" items={d.leftOut} />}
          {d.rejected.length > 0 && <Notes title="Removed because your resume does not support it" items={d.rejected} />}

          <section className="card">
            <h2>{needsApproval ? 'Approve' : 'Approved'}</h2>
            <div className="actions">
              {needsApproval && <button className="primary" disabled={!!busy} onClick={() => approve(t.id)}>I checked it, approve</button>}
              {!needsApproval && (
                <>
                  <button className="primary" disabled={!!busy} onClick={() => run('Making the file…', () => download(`/resumes/${t.id}/file`))}>Download Word file</button>
                  <button disabled={!!busy} onClick={() => run('Making the file…', () => download(`/resumes/${t.id}/pdf`))}>Download PDF</button>
                </>
              )}
            </div>
            <p className="hint">This draft cost about ${t.costUsd.toFixed(2)}.</p>
          </section>
        </>
      )}
    </>
  )
}

function FreeCheck({ jobId }: { jobId: number }) {
  const [check, setCheck] = useState<AtsCheck>()
  const [error, setError] = useState('')
  useEffect(() => {
    api<AtsCheck>(`/jobs/${jobId}/ats`).then(setCheck).catch((e) => setError(messageOf(e)))
  }, [jobId])
  return (
    <section className="card">
      <h2>Free check of your main resume</h2>
      {error && <p>{error}</p>}
      {check && (check.score === null ? <p>This listing names too few known skill words to give a score.</p> : (
        <>
          <p>Estimated ATS keyword score: <strong className="score">{check.score}%</strong></p>
          {check.found.length > 0 && <p>In your resume: {check.found.join(', ')}</p>}
          {check.missing.length > 0 && <p>Not found: {check.missing.join(', ')}</p>}
        </>
      ))}
      <p className="hint">Runs on your computer and sends nothing. It only looks for known skill words. A draft by Claude checks the job's real requirements.</p>
    </section>
  )
}

function Wording({ text, keep, toggle, typed, edit }: {
  text: DraftText; keep: string[]; toggle: (id: string) => void; typed: string | undefined; edit: (id: string, text: string | null) => void
}) {
  const original = keep.includes(text.id)
  const same = text.text === text.original
  const current = original ? text.original : text.text
  if (typed !== undefined)
    return (
      <li>
        <textarea rows={3} maxLength={1000} aria-label="Your wording" value={typed} onChange={(e) => edit(text.id, e.target.value)} />
        <div className="hint">These words are used exactly as you type them. Leave it blank to drop the line.</div>
        <button onClick={() => edit(text.id, null)}>Undo my typing</button>
      </li>
    )
  return (
    <li>
      {current} <button className="small" aria-label={`Edit: ${current}`} onClick={() => edit(text.id, current)}>Edit</button>
      {text.note ? <div className="hint">{text.note}</div> : !same && (
        <>
          {!original && text.original && <div className="hint">Yours: {text.original}</div>}
          {!original && text.newWords.length > 0 && <div className="hint">New words to check: {text.newWords.join(', ')}</div>}
          <label className="check">
            <input type="checkbox" checked={original} onChange={() => toggle(text.id)} />
            {text.original ? 'Keep my wording' : 'Leave this out'}
          </label>
        </>
      )}
    </li>
  )
}

function SentPreview() {
  const [preview, setPreview] = useState<{ sent: string[]; removed: string[] }>()
  const [error, setError] = useState('')
  function load(open: boolean) {
    if (!open) return
    setError('')
    api<{ sent: string[]; removed: string[] }>('/resumes/preview').then(setPreview).catch((e) => setError(messageOf(e)))
  }
  return (
    <details onToggle={(e) => load(e.currentTarget.open)}>
      <summary>See what will be sent</summary>
      {error && <p role="alert">{error}</p>}
      {preview && (
        <>
          <p className="hint">If you see something private here, remove it from your resume file and save the file again on the Profile page.</p>
          <ul>{preview.sent.map((x, i) => <li key={i}>{x}</li>)}</ul>
          {preview.removed.length > 0 && <p className="hint">Not sent: {preview.removed.join('; ')}</p>}
        </>
      )}
    </details>
  )
}

const Notes = ({ title, items }: { title: string; items: string[] }) => (
  <section className="card">
    <h2>{title}</h2>
    <ul>{items.map((x, i) => <li key={i}>{x}</li>)}</ul>
  </section>
)

function texts(job: JobResume): DraftText[] {
  const d = job.tailored?.draft
  return d ? [...(d.summary ? [d.summary] : []), ...d.sections.flatMap((s) => s.entries.flatMap((e) => e.bullets))] : []
}
