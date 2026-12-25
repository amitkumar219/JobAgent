import { useCallback, useEffect, useState } from 'react'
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
                  {view !== 'Hidden' && <button onClick={() => openResume(j.id)}>Tailor resume</button>}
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
    </>
  )
}
