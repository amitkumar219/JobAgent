import { useCallback, useEffect, useState, type FormEvent } from 'react'
import { api, messageOf, type Job, type JobStatus, type Monitor } from './api'

const views: [JobStatus, string][] = [['New', 'New'], ['Saved', 'Saved'], ['Applied', 'Applied'], ['Hidden', 'Hidden']]
const emptyText = {
  New: 'No matching jobs. If you have not set your role yet, open the Search page. Otherwise try a lower minimum match or more titles.',
  Saved: 'No saved jobs yet.',
  Applied: 'No applied jobs yet.',
  Hidden: 'No hidden jobs.',
}

export function JobsPage({ openResume, openApply }: { openResume: (jobId: number) => void; openApply: (jobId: number) => void }) {
  const [view, setView] = useState<JobStatus>('New')
  const [jobs, setJobs] = useState<Job[]>()
  const [monitor, setMonitor] = useState<Monitor>()
  const [error, setError] = useState('')
  const lastChecked = monitor?.lastCheckedAt

  useEffect(() => {
    let active = true
    const refresh = () =>
      api<Monitor>('/monitor').then((m) => active && setMonitor(m)).catch((e) => active && setError(messageOf(e)))
    void refresh()
    const timer = setInterval(refresh, 3000)
    return () => {
      active = false
      clearInterval(timer)
    }
  }, [])

  const load = useCallback(() => api<Job[]>(`/jobs?status=${view}`), [view])
  // Loads again after each finished check.
  useEffect(() => {
    let active = true
    load().then((j) => active && setJobs(j)).catch((e) => active && setError(messageOf(e)))
    return () => {
      active = false
    }
  }, [load, lastChecked])

  async function run(work: () => Promise<unknown>) {
    setError('')
    try {
      await work()
    } catch (e) {
      setError(messageOf(e))
    }
  }

  const check = () => run(async () => setMonitor(await api<Monitor>('/monitor/check', 'POST')))
  const queue = (job: Job) =>
    run(async () => {
      await api(`/jobs/${job.id}/queue`, job.queued ? 'DELETE' : 'POST')
      setJobs(await load())
    })
  const move = (job: Job, status: JobStatus) =>
    run(async () => {
      await api(`/jobs/${job.id}/status`, 'PUT', { status })
      setJobs(await load())
    })

  return (
    <>
      <div className="row">
        <h1>Jobs</h1>
        <button disabled={!monitor || monitor.checking} onClick={check}>
          {monitor?.checking ? 'Checking…' : 'Check now'}
        </button>
      </div>
      <p className="hint" role="status">
        {monitor?.checking
          ? 'Checking companies. This can take a minute.'
          : lastChecked ? `Last checked ${new Date(lastChecked).toLocaleString()}. ${monitor?.message ?? ''}` : 'Not checked yet.'}
      </p>
      {error && <p role="alert">{error}</p>}
      <div className="tabs">
        {views.map(([status, label]) => (
          <button key={status} aria-pressed={status === view} onClick={() => { setJobs(undefined); setView(status) }}>{label}</button>
        ))}
      </div>
      {jobs?.length === 0 && <p>{emptyText[view]}</p>}
      {jobs && jobs.length > 0 && (
        <>
          <p className="hint">{jobs.length === 200 ? 'Showing the best 200 jobs' : `${jobs.length} job${jobs.length === 1 ? '' : 's'}`}</p>
          <ul className="card">
            {jobs.map((j) => (
              <li key={j.id}>
                <div className="row">
                  <div>
                    <a href={j.url} target="_blank" rel="noreferrer"><strong>{j.title}</strong></a>
                    <div>{j.company} · {j.location}{j.closed && ' · Closed'}</div>
                  </div>
                  {j.score !== null && <strong className="score">{j.score}%</strong>}
                </div>
                <div className="hint">
                  {j.reasons} {j.postedAt && `Posted ${new Date(j.postedAt).toLocaleDateString()}.`}
                </div>
                <div className="actions">
                  {(view === 'New' || view === 'Saved') && !j.closed && <button className="primary" onClick={() => openApply(j.id)}>Apply</button>}
                  {(view === 'New' || view === 'Saved') && !j.closed && <button onClick={() => queue(j)}>{j.queued ? 'Take out of queue' : 'Add to queue'}</button>}
                  {view !== 'Hidden' && <button onClick={() => openResume(j.id)}>Check or tailor resume</button>}
                  {view !== 'Saved' && view !== 'Applied' && <button onClick={() => move(j, 'Saved')}>Save</button>}
                  {view !== 'Applied' && <button onClick={() => move(j, 'Applied')}>I applied</button>}
                  {view === 'New' && <button onClick={() => move(j, 'Hidden')}>Hide</button>}
                  {view !== 'New' && <button onClick={() => move(j, 'New')}>Move to New</button>}
                </div>
              </li>
            ))}
          </ul>
        </>
      )}
      <AddJob added={() => { setJobs(undefined); setView('Saved'); if (view === 'Saved') void run(async () => setJobs(await load())) }} />
    </>
  )
}

const empty = { company: '', title: '', location: '', url: '', description: '' }

function AddJob({ added }: { added: () => void }) {
  const [entry, setEntry] = useState(empty)
  const [error, setError] = useState('')
  async function add(event: FormEvent) {
    event.preventDefault()
    setError('')
    try {
      await api('/jobs', 'POST', entry)
      setEntry(empty)
      added()
    } catch (e) {
      setError(messageOf(e))
    }
  }
  const text = (key: keyof typeof empty, label: string, max: number, type = 'text', required = true) => (
    <label>
      {label}
      <input required={required} type={type} maxLength={max} value={entry[key]} onChange={(e) => setEntry({ ...entry, [key]: e.target.value })} />
    </label>
  )
  return (
    <details className="card">
      <summary>Add a job by link</summary>
      <form onSubmit={add}>
        <p className="hint">For a company site that the app cannot read. The job goes to Saved, and you can tailor your resume and apply from there.</p>
        <div className="grid">
          {text('company', 'Company', 100)}
          {text('title', 'Job title', 300)}
          {text('url', 'Job address', 1000, 'url')}
          {text('location', 'Place', 300, 'text', false)}
        </div>
        <label>
          Job text, copied from the page
          <textarea rows={6} maxLength={20000} value={entry.description} onChange={(e) => setEntry({ ...entry, description: e.target.value })} />
        </label>
        <button className="primary">Add job</button>
        {error && <p role="alert">{error}</p>}
      </form>
    </details>
  )
}
