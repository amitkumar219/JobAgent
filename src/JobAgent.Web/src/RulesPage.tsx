import { useEffect, useState, type FormEvent } from 'react'
import { api, messageOf, type Decision, type Settings } from './api'

const labels = { Submit: 'Submit', AskUser: 'Ask you first', Pause: 'Pause for you', Stop: 'Do not apply' }

export function RulesPage() {
  const [settings, setSettings] = useState<Settings>()
  const [note, setNote] = useState('')
  const [error, setError] = useState('')
  const [decision, setDecision] = useState<Decision>()
  const [job, setJob] = useState({
    jobUrl: '', matchScore: 90, resumeApproved: true, unansweredQuestions: 0,
    hasSalaryOrLegalQuestion: false, hasSecurityCheck: false,
  })

  useEffect(() => {
    api<Settings>('/settings').then(setSettings).catch((e) => setError(messageOf(e)))
  }, [])

  async function save(event: FormEvent) {
    event.preventDefault()
    setError('')
    setNote('')
    try {
      setSettings(await api<Settings>('/settings', 'PUT', settings))
      setNote('Rules saved.')
      setDecision(undefined)
    } catch (e) {
      setError(messageOf(e))
    }
  }

  async function check(event: FormEvent) {
    event.preventDefault()
    setError('')
    try {
      setDecision(await api<Decision>('/decision', 'POST', job))
    } catch (e) {
      setDecision(undefined)
      setError(messageOf(e))
    }
  }

  const flag = (key: 'resumeApproved' | 'hasSalaryOrLegalQuestion' | 'hasSecurityCheck', text: string) => (
    <label className="check">
      <input type="checkbox" checked={job[key]} onChange={(e) => setJob({ ...job, [key]: e.target.checked })} />
      {text}
    </label>
  )

  return (
    <>
      <h1>Apply rules</h1>
      {error && <p role="alert">{error}</p>}
      {settings && (
        <form className="card" onSubmit={save}>
          <h2>Your rules</h2>
          <label className="check">
            <input type="checkbox" checked={settings.autoSubmit}
              onChange={(e) => setSettings({ ...settings, autoSubmit: e.target.checked })} />
            Submit strong matches without asking me
          </label>
          <p className="hint">
            When this is on, the agent sends an application by itself only if the job has an approved tailored resume, every
            required question is answered, there is no salary or legal question, the match is high enough and the site has no robot
            check. Greenhouse, Lever and Ashby check for robots, so there you press Submit. On Workday, the site may fill in
            your work history from the resume, and you would not see it before it is sent.
          </p>
          <label className="check">
            <input type="checkbox" checked={settings.trustSavedAnswers}
              onChange={(e) => setSettings({ ...settings, trustSavedAnswers: e.target.checked })} />
            Also when it answered salary, legal or personal questions from my saved answers
          </label>
          <p className="hint">
            This covers ticks such as "I accept the terms" and pages with voluntary questions, but only with an answer you saved for
            exactly that question. Such statements are made in your name, so keep your saved answers correct.
          </p>
          <div className="grid">
            <label>
              Minimum match (%)
              <input required type="number" min={50} max={100} value={settings.minMatchScore}
                onChange={(e) => setSettings({ ...settings, minMatchScore: Number(e.target.value) })} />
            </label>
            <label>
              Agent applications per day, also counting those the site did not confirm
              <input required type="number" min={1} max={25} value={settings.dailyLimit}
                onChange={(e) => setSettings({ ...settings, dailyLimit: Number(e.target.value) })} />
            </label>
          </div>
          <button className="primary">Save rules</button> <span role="status">{note}</span>
        </form>
      )}

      <form className="card" onSubmit={check}>
        <h2>Test your rules</h2>
        <p className="hint">See what the agent would do. This does not apply for any job.</p>
        <div className="grid">
          <label>
            Job address
            <input required type="url" placeholder="https://" value={job.jobUrl}
              onChange={(e) => setJob({ ...job, jobUrl: e.target.value })} />
          </label>
          <label>
            Match (%)
            <input required type="number" min={0} max={100} value={job.matchScore}
              onChange={(e) => setJob({ ...job, matchScore: Number(e.target.value) })} />
          </label>
          <label>
            Questions without a saved answer
            <input required type="number" min={0} value={job.unansweredQuestions}
              onChange={(e) => setJob({ ...job, unansweredQuestions: Number(e.target.value) })} />
          </label>
        </div>
        {flag('resumeApproved', 'I approved the resume for this job')}
        {flag('hasSalaryOrLegalQuestion', 'It asks about salary or needs a legal declaration')}
        {flag('hasSecurityCheck', 'It shows a CAPTCHA, code or security warning')}
        <button className="primary">Check</button>
        <div role="status">
          {decision && (
            <div className={`result ${decision.action}`}>
              <strong>{labels[decision.action]}</strong>
              <ul>{decision.reasons.map((r) => <li key={r}>{r}</li>)}</ul>
            </div>
          )}
        </div>
      </form>
    </>
  )
}
