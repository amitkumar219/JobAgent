import { useEffect, useState, type FormEvent } from 'react'
import { api, messageOf, type AgentField, type AgentState, type ApplyPlan, type TailoredSummary } from './api'

const titles = {
  Idle: 'Not running', Running: 'Working', NeedsYou: 'Needs you', ReadyForReview: 'Ready for your review', Submitted: 'Application sent', Stopped: 'Stopped',
}
const results = { Filled: 'Filled', AlreadyFilled: 'Already filled', NeedsYou: 'Needs you', LeftEmpty: 'Optional, left empty' }

export function AgentPage({ jobId, openResume }: { jobId?: number; openResume: (jobId: number) => void }) {
  const [plan, setPlan] = useState<ApplyPlan>()
  const [state, setState] = useState<AgentState>()
  const [approveAccount, setApproveAccount] = useState(false)
  const [newAccount, setNewAccount] = useState(false)
  const [securityCheck, setSecurityCheck] = useState(false)
  const [resumes, setResumes] = useState<TailoredSummary[]>([])
  const [resumeId, setResumeId] = useState('')
  const [error, setError] = useState('')
  const [busy, setBusy] = useState(false)

  useEffect(() => {
    let active = true
    const refresh = () =>
      api<AgentState>('/agent')
        .then((s) => {
          if (active) setState(s)
        })
        .catch((e) => {
          if (active) setError(messageOf(e))
        })
    void refresh()
    if (jobId) {
      api<ApplyPlan>(`/jobs/${jobId}/apply`)
        .then((p) => active && setPlan(p))
        .catch((e) => active && setError(messageOf(e)))
    }
    api<TailoredSummary[]>('/resumes')
      .then((r) => active && setResumes(r.filter((x) => x.approved)))
      .catch((e) => active && setError(messageOf(e)))
    const timer = setInterval(refresh, 1000)
    return () => {
      active = false
      clearInterval(timer)
    }
  }, [jobId])

  async function send(path: string, body?: unknown) {
    setBusy(true)
    setError('')
    try {
      setState(await api<AgentState>(path, 'POST', body))
    } catch (e) {
      setError(messageOf(e))
    } finally {
      setBusy(false)
    }
  }

  /** Saves the answer and lets the agent fill the page again with it. */
  async function answer(question: string, text: string) {
    setError('')
    try {
      await api('/answers', 'POST', { question, answer: text })
      setState(await api<AgentState>('/agent/continue', 'POST'))
    } catch (e) {
      setError(messageOf(e))
    }
  }

  const waiting = state?.status === 'ReadyForReview' && !!state.job
  const working = state?.status === 'Running' || state?.status === 'NeedsYou' || waiting
  return (
    <>
      <h1>Agent</h1>
      <p className="hint">
        Opens Chrome and fills an application from your profile and saved answers. You check it and press Submit, unless you
        turned on automatic submit on the Rules page. To start, click Apply next to a job.
      </p>
      {error && <p role="alert">{error}</p>}
      {plan && (
        <section className="card">
          <h2>Apply for {plan.title}</h2>
          <p>{plan.company} · Resume: {plan.resumeName ?? 'none'}</p>
          {plan.problems.length > 0 && <ul>{plan.problems.map((p) => <li key={p} className="danger">{p}</li>)}</ul>}
          {plan.notes.length > 0 && <ul className="hint">{plan.notes.map((n) => <li key={n}>{n}</li>)}</ul>}
          <p className="hint">
            Your details and resume are entered on the company's form, and some forms upload the resume at once. You check
            the form, complete what is missing and press Submit in Chrome.
          </p>
          {plan.account && (plan.account.saved ? (
            <p>{plan.account.registered ? 'Signs in' : 'Creates your account'} at {plan.account.site} as {plan.account.email}, with the password in your vault.</p>
          ) : (
            <>
              <p>
                This company needs an account at {plan.account.site}. The agent can create one for {plan.account.email} with a new
                random password, kept in your vault. If you already have an account there, add it on the Vault page instead.
              </p>
              <label className="check">
                <input type="checkbox" checked={approveAccount} onChange={(e) => setApproveAccount(e.target.checked)} />
                <span>
                  Create this account for me. I have read the terms and privacy notice on
                  the <a href={`${plan.account.site}`} target="_blank" rel="noreferrer">company site</a>, and the agent may accept them for me.
                </span>
              </label>
            </>
          ))}
          <button className="primary" disabled={busy || working || plan.problems.length > 0 || (!!plan.account && !plan.account.saved && !approveAccount)}
            onClick={() => send(`/jobs/${plan.jobId}/apply`, { approveAccount })}>
            {plan.assisted ? 'Open the job page' : 'Fill in the application'}
          </button>{' '}
          <button onClick={() => openResume(plan.jobId)}>{plan.tailored ? 'See tailored resume' : 'Tailor resume'}</button>
        </section>
      )}
      {state && state.status !== 'Idle' && (
        <section className="card">
          <div role="status">
            <h2>{titles[state.status]}</h2>
            {state.job && <p><strong>{state.job}</strong></p>}
            <p>{state.message}</p>
            {waiting && <p>Check every answer in Chrome, then press Submit there. The agent notices the confirmation and records it.</p>}
          </div>
          {(state.status === 'NeedsYou' || waiting) && <><button className="primary" disabled={busy} onClick={() => send('/agent/continue')}>{waiting ? 'Fill in again' : 'Continue'}</button>{' '}</>}
          <button disabled={busy || state.status === 'Stopped'} onClick={() => send('/agent/stop')}>Stop and close browser</button>
          <ul>
            {openFirst(state.fields).map((f, i) => (
              <li key={i}>
                <div className="row">
                  <div>
                    {f.label}
                    <div className="hint">{f.page}</div>
                  </div>
                  <span className={f.status === 'NeedsYou' ? 'danger' : 'hint'}>{results[f.status]}</span>
                </div>
                {(state.status === 'NeedsYou' || waiting) && f.kind && (f.status === 'NeedsYou' || f.status === 'LeftEmpty') && (
                  <AnswerForm key={`${f.page}|${f.label}`} field={f} save={(text) => answer(f.label, text)} />
                )}
              </li>
            ))}
          </ul>
          {state.fields.some((f) => f.status === 'NeedsYou') && (
            <p className="hint">An answer you save here is filled in now and used again whenever a site asks exactly the same question.</p>
          )}
        </section>
      )}
      <section className="card">
        <h2>Practice application</h2>
        <label>
          Resume to upload
          <select className="wide" value={resumeId} onChange={(e) => setResumeId(e.target.value)}>
            <option value="">Resume from my profile</option>
            {resumes.map((r) => <option key={r.id} value={r.id}>Tailored: {r.title}, {r.company}</option>)}
          </select>
        </label>
        <label className="check">
          <input type="checkbox" checked={securityCheck} onChange={(e) => setSecurityCheck(e.target.checked)} />
          Include a security check, to see the agent pause for you
        </label>
        <label className="check">
          <input type="checkbox" checked={newAccount} onChange={(e) => setNewAccount(e.target.checked)} />
          Let the agent create a new account first
        </label>
        <button className="primary" disabled={busy || working} onClick={() => send('/agent/practice', { securityCheck, newAccount, resumeId: resumeId ? Number(resumeId) : null })}>
          Start practice
        </button>
      </section>
    </>
  )
}

/** The questions that wait for the user go on top. */
const openFirst = (fields: AgentField[]) => [...fields.filter((f) => f.status === 'NeedsYou'), ...fields.filter((f) => f.status !== 'NeedsYou')]

function AnswerForm({ field, save }: { field: AgentField; save: (text: string) => Promise<void> }) {
  const [text, setText] = useState('')
  const [several, setSeveral] = useState<string[]>([])
  const [busy, setBusy] = useState(false)
  const options = field.options ?? []
  const isTick = field.kind === 'checkbox'
  async function send(answer: string) {
    setBusy(true)
    await save(answer)
    setBusy(false)
  }
  function submit(event: FormEvent) {
    event.preventDefault()
    void send(isTick && options.length > 1 ? several.join(', ') : text)
  }

  if (isTick && options.length < 2)
    return <button disabled={busy} onClick={() => send('Yes')}>I agree, tick it and remember</button>
  return (
    <form className="answer" onSubmit={submit}>
      {isTick ? (
        options.map((o) => (
          <label key={o} className="check">
            <input type="checkbox" checked={several.includes(o)}
              onChange={(e) => setSeveral(e.target.checked ? [...several, o] : several.filter((x) => x !== o))} />
            {o}
          </label>
        ))
      ) : options.length > 0 ? (
        <select required aria-label={`Answer: ${field.label}`} value={text} onChange={(e) => setText(e.target.value)}>
          <option value="">Choose</option>
          {options.map((o) => <option key={o}>{o}</option>)}
        </select>
      ) : (
        <input required maxLength={2000} aria-label={`Answer: ${field.label}`} value={text} onChange={(e) => setText(e.target.value)}
          placeholder={field.kind === 'text' ? 'Your answer' : 'The choice, exactly as in the site\'s list'} />
      )}
      <button disabled={busy || (isTick && several.length === 0)}>Save and fill in</button>
    </form>
  )
}
