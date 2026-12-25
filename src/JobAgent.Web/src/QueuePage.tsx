import { useCallback, useEffect, useState } from 'react'
import { api, messageOf, type AgentState, type Queue, type Settings } from './api'

const steps = {
  Ready: 'Ready', NeedsResume: 'Needs a resume', NeedsApproval: 'Approve the resume', NeedsAccount: 'Approve the account', Blocked: 'Cannot start', Stopped: 'Not finished',
}
type Switch = 'autoQueue' | 'autoTailor' | 'autoApprove' | 'runQueue'

export function QueuePage({ openResume, openApply }: { openResume: (jobId: number) => void; openApply: (jobId?: number) => void }) {
  const [queue, setQueue] = useState<Queue>()
  const [settings, setSettings] = useState<Settings>()
  const [agent, setAgent] = useState<AgentState>()
  const [error, setError] = useState('')
  const [busy, setBusy] = useState(false)

  const load = useCallback(async () => {
    const [q, a] = await Promise.all([api<Queue>('/queue'), api<AgentState>('/agent')])
    setQueue(q)
    setAgent(a)
  }, [])
  useEffect(() => {
    const refresh = () => load().catch((e) => setError(messageOf(e)))
    void refresh()
    api<Settings>('/settings').then(setSettings).catch((e) => setError(messageOf(e)))
    const timer = setInterval(refresh, 3000)
    return () => clearInterval(timer)
  }, [load])

  async function run(work: () => Promise<unknown>) {
    setBusy(true)
    setError('')
    try {
      await work()
      await load()
    } catch (e) {
      setError(messageOf(e))
    } finally {
      setBusy(false)
    }
  }
  const change = (key: Switch, on: boolean) => run(async () => setSettings(await api<Settings>('/queue/settings', 'PUT', { ...settings, [key]: on })))
  const option = (key: Switch, text: string, hint: string) => (
    <>
      <label className="check">
        <input type="checkbox" checked={settings![key]} disabled={busy} onChange={(e) => change(key, e.target.checked)} />
        {text}
      </label>
      <p className="hint">{hint}</p>
    </>
  )

  const open = agent && (agent.status === 'Running' || agent.status === 'NeedsYou' || (agent.status === 'ReadyForReview' && agent.job))
  return (
    <>
      <h1>Queue</h1>
      <p className="hint">Jobs the agent applies for, best match first, one at a time. Add a job with "Add to queue" on the Jobs page.</p>
      {error && <p role="alert">{error}</p>}
      {settings && (
        <section className="card">
          <h2>What runs by itself</h2>
          {option('autoQueue', `Add new matches of ${settings.minMatchScore}% or more`, 'Up to 25 jobs wait at a time. Change the minimum on the Rules page.')}
          {option('autoTailor', 'Write a resume draft for each queued job', `Claude writes it, for roughly ₹5 to ₹15 each. At most ${settings.dailyLimit} drafts a day, your daily limit on the Rules page.`)}
          {option('autoApprove', 'Approve the drafts of queued jobs for me', 'Every line with a word that is not in your resume keeps your own wording. You do not see the resume before it is used.')}
          {option('runQueue', 'Open the applications one after another',
            settings.autoSubmit
              ? 'The agent sends an application by itself when all your rules are met. Otherwise it waits for you and Windows shows a notification.'
              : 'The agent fills in each form and waits until you press Submit. To let it send strong matches, turn that on on the Rules page.')}
        </section>
      )}
      {open && (
        <section className="card">
          <h2>Open now</h2>
          <p><strong>{agent.job ?? 'Practice application'}</strong></p>
          <p>{agent.message}</p>
          <div className="actions">
            <button className="primary" onClick={() => openApply()}>See details</button>
            <button disabled={busy} onClick={() => run(() => api('/queue/skip', 'POST'))}>Close it and go on</button>
          </div>
        </section>
      )}
      {queue?.paused && settings?.runQueue && (
        <section className="card">
          <p>The queue is paused, because you stopped the agent.</p>
          <button className="primary" disabled={busy} onClick={() => run(() => api('/queue/resume', 'POST'))}>Continue the queue</button>
        </section>
      )}
      {queue?.message && <p role="status">{queue.message}</p>}
      {queue?.items.length === 0 && !open && <p>The queue is empty.</p>}
      {queue && queue.items.length > 0 && (
        <ul className="card">
          {queue.items.filter((i) => !open || agent.job !== `${i.title}, ${i.company}`).map((i) => (
            <li key={i.jobId}>
              <div className="row">
                <div>
                  <strong>{i.title}</strong>
                  <div>{i.company}</div>
                </div>
                {i.score !== null && <strong className="score">{i.score}%</strong>}
              </div>
              <div className="hint"><strong className={i.step === 'Ready' ? 'score' : undefined}>{steps[i.step]}.</strong> {i.note}</div>
              <div className="actions">
                {i.step === 'NeedsApproval' || i.step === 'NeedsResume'
                  ? <button className="primary" onClick={() => openResume(i.jobId)}>Open resume</button>
                  : i.step === 'Stopped' ? <button className="primary" disabled={busy} onClick={() => run(() => api(`/jobs/${i.jobId}/queue`, 'POST'))}>Try again</button>
                    : <button className="primary" onClick={() => openApply(i.jobId)}>{i.step === 'NeedsAccount' ? 'Approve account' : 'Open'}</button>}
                <button disabled={busy} onClick={() => run(() => api(`/jobs/${i.jobId}/queue`, 'DELETE'))}>Remove</button>
              </div>
            </li>
          ))}
        </ul>
      )}
    </>
  )
}
