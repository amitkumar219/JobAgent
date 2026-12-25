import { useEffect, useState, type FormEvent, type ReactNode } from 'react'
import { api, messageOf, type Alerts, type AppSettings, type Learning, type Search, type Source } from './api'

/** Runs an action for one card and shows its result inside that card. */
function useResult() {
  const [result, setResult] = useState({ text: '', bad: false })
  const [busy, setBusy] = useState(false)
  async function run(work: () => Promise<unknown>, done: string) {
    setBusy(true)
    setResult({ text: '', bad: false })
    try {
      await work()
      setResult({ text: done, bad: false })
    } catch (e) {
      setResult({ text: messageOf(e), bad: true })
    } finally {
      setBusy(false)
    }
  }
  const view: ReactNode = <p role={result.bad ? 'alert' : 'status'}>{result.text}</p>
  return { run, busy, view: result.text ? view : null }
}

export function SearchPage() {
  return (
    <>
      <h1>Job search</h1>
      <SearchCard />
      <LearningCard />
      <SourcesCard />
      <AppCard />
      <AlertsCard />
    </>
  )
}

function SearchCard() {
  const [search, setSearch] = useState<Search>()
  const { run, busy, view } = useResult()
  useEffect(() => void run(async () => setSearch(await api<Search>('/search')), ''), [])

  const text = (key: 'titles' | 'skills' | 'locations' | 'excludeWords', label: string, placeholder: string, required = false) => (
    <label>
      {label}
      <input required={required} maxLength={1000} placeholder={placeholder} value={search![key]}
        onChange={(e) => setSearch({ ...search!, [key]: e.target.value })} />
    </label>
  )
  function save(event: FormEvent) {
    event.preventDefault()
    void run(async () => setSearch(await api<Search>('/search', 'PUT', search)), 'Search saved. See your matches on the Jobs page.')
  }

  return (
    <form className="card" onSubmit={save}>
      <h2>What you are looking for</h2>
      <p className="hint">Separate several entries with commas.</p>
      {search && (
        <>
          <div className="grid">
            {text('titles', 'Job titles', '.NET Developer, Full Stack Engineer', true)}
            {text('skills', 'Skills', 'C#, SQL, React')}
            {text('locations', 'Cities, or India for all', 'Pune, Bengaluru, Remote')}
            {text('excludeWords', 'Skip titles with these words', 'Intern, Manager')}
            <label>
              Years of experience
              <input type="number" min={0} max={50} value={search.yearsExperience ?? ''}
                onChange={(e) => setSearch({ ...search, yearsExperience: e.target.value === '' ? null : Number(e.target.value) })} />
            </label>
            <label>
              Show matches from (%)
              <input required type="number" min={0} max={100} value={search.minScore}
                onChange={(e) => setSearch({ ...search, minScore: Number(e.target.value) })} />
            </label>
          </div>
          <button className="primary" disabled={busy}>Save search</button>
        </>
      )}
      {view}
    </form>
  )
}

function SourcesCard() {
  const [sources, setSources] = useState<Source[]>([])
  const [entry, setEntry] = useState({ name: '', url: '' })
  const { run, busy, view } = useResult()
  const load = async () => setSources(await api<Source[]>('/sources'))
  useEffect(() => void run(load, ''), [])

  const toggle = (source: Source) =>
    run(async () => {
      await api(`/sources/${source.id}`, 'PUT', { enabled: !source.enabled })
      await load()
    }, 'Company list saved.')
  function add(event: FormEvent) {
    event.preventDefault()
    void run(async () => {
      await api('/sources', 'POST', entry)
      setEntry({ name: '', url: '' })
      await load()
    }, 'Company added.')
  }

  return (
    <section className="card">
      <h2>Companies to check</h2>
      {sources.map((s) => (
        <label key={s.id} className="check">
          <input type="checkbox" checked={s.enabled} disabled={busy} onChange={() => toggle(s)} />
          <span>{s.name}{s.lastError && <span className="danger"> · {s.lastError}</span>}</span>
        </label>
      ))}
      <form onSubmit={add}>
        <p className="hint">Add the job page of any company. Workday, Greenhouse, Lever, Ashby, SmartRecruiters, Oracle and Amazon are read directly. Other sites work if they publish their jobs for search engines; you are told at once if one does not. Large sites are searched with your first 5 job titles.</p>
        <div className="grid">
          <label>
            Company name
            <input required maxLength={200} value={entry.name} onChange={(e) => setEntry({ ...entry, name: e.target.value })} />
          </label>
          <label>
            Job page address
            <input required type="url" placeholder="https://company.wd5.myworkdayjobs.com/Careers" value={entry.url}
              onChange={(e) => setEntry({ ...entry, url: e.target.value })} />
          </label>
        </div>
        <button className="primary" disabled={busy}>Add company</button>
      </form>
      {view}
    </section>
  )
}

function LearningCard() {
  const [learning, setLearning] = useState<Learning>()
  const { run, view } = useResult()
  useEffect(() => void run(async () => setLearning(await api<Learning>('/learning')), ''), [])
  return (
    <section className="card">
      <h2>What the match score learns</h2>
      {learning && (
        <ul>
          <li>
            {learning.comparesResume ? 'Your resume is compared with every job.' : 'Save your resume on the Profile page, so jobs can be compared with it.'}
          </li>
          <li>
            {learning.liked < learning.needed || learning.hidden < learning.needed
              ? `Learning from your choices starts at ${learning.needed} jobs saved or applied for and ${learning.needed} hidden. So far: ${learning.liked} and ${learning.hidden}.`
              : learning.active
                ? `Your choices are used. The model picks the job you like ${Math.round((learning.quality ?? 0) * 100)}% of the time when shown one you like and one you hid.`
                : 'Your choices do not show a clear pattern yet, so they are not used. This is checked again with every job check.'}
          </li>
        </ul>
      )}
      <p className="hint">Each can move a score by up to 10 points. This runs on your computer and sends nothing.</p>
      {view}
    </section>
  )
}

function AppCard() {
  const [app, setApp] = useState<AppSettings>()
  const { run, busy, view } = useResult()
  useEffect(() => void run(async () => setApp(await api<AppSettings>('/app')), ''), [])
  const save = (next: AppSettings) => run(async () => setApp(await api<AppSettings>('/app', 'PUT', next)), 'Saved.')
  function stop() {
    if (confirm('Stop Job Agent? Job checks and emails stop until you start it again.'))
      void run(() => api('/app/stop', 'POST'), 'Job Agent has stopped. You can close this page.')
  }
  return (
    <section className="card">
      <h2>On this computer</h2>
      {app && (
        <>
          <label className="check">
            <input type="checkbox" checked={app.autoStart} disabled={busy} onChange={(e) => save({ ...app, autoStart: e.target.checked })} />
            Start Job Agent when I sign in to Windows
          </label>
          <p className="hint">It runs hidden and checks for jobs every 6 hours. Open this address any time to see it.</p>
          <label className="check">
            <input type="checkbox" checked={app.desktop} disabled={busy} onChange={(e) => save({ ...app, desktop: e.target.checked })} />
            Show a Windows notification for new matches and when the agent needs me
          </label>
          <div className="actions">
            <button disabled={busy} onClick={() => run(() => api('/alerts/desktop-test', 'POST'), 'Sent. If nothing appears, check Notifications in Windows Settings.')}>
              Test notification
            </button>
            <button className="danger" disabled={busy} onClick={stop}>Stop Job Agent</button>
          </div>
        </>
      )}
      {view}
    </section>
  )
}

function AlertsCard() {
  const [alerts, setAlerts] = useState<Alerts>()
  const [password, setPassword] = useState('')
  const { run, busy, view } = useResult()
  useEffect(() => void run(async () => setAlerts(await api<Alerts>('/alerts')), ''), [])

  function save(event: FormEvent) {
    event.preventDefault()
    void run(async () => {
      setAlerts(await api<Alerts>('/alerts', 'PUT', { ...alerts, password: password || null }))
      setPassword('')
    }, 'Alert settings saved.')
  }

  return (
    <form className="card" onSubmit={save}>
      <h2>Daily email</h2>
      <p className="hint">
        One email a day with new matches. It is sent only while this app is running. If the app is closed at that hour, the
        email goes out the next time you open it that day.
      </p>
      {alerts && (
        <>
          <label className="check">
            <input type="checkbox" checked={alerts.enabled} onChange={(e) => setAlerts({ ...alerts, enabled: e.target.checked })} />
            Send me a daily email
          </label>
          <div className="grid">
            <label>
              Send after
              <select value={alerts.hour} onChange={(e) => setAlerts({ ...alerts, hour: Number(e.target.value) })}>
                {Array.from({ length: 24 }, (_, h) => <option key={h} value={h}>{String(h).padStart(2, '0')}:00</option>)}
              </select>
            </label>
            <label>
              Send to
              <input required type="email" maxLength={200} value={alerts.sendTo} onChange={(e) => setAlerts({ ...alerts, sendTo: e.target.value })} />
            </label>
            <label>
              Send from (your email login)
              <input required type="email" maxLength={200} value={alerts.smtpUser} onChange={(e) => setAlerts({ ...alerts, smtpUser: e.target.value })} />
            </label>
            <label>
              App password
              <input type="password" autoComplete="new-password" maxLength={256} value={password}
                placeholder={alerts.hasPassword ? 'Saved. Leave blank to keep it' : ''} onChange={(e) => setPassword(e.target.value)} />
            </label>
            <label>
              Email server
              <input required maxLength={200} value={alerts.smtpHost} onChange={(e) => setAlerts({ ...alerts, smtpHost: e.target.value })} />
            </label>
            <label>
              Port
              <input required type="number" min={1} max={65535} value={alerts.smtpPort}
                onChange={(e) => setAlerts({ ...alerts, smtpPort: Number(e.target.value) })} />
            </label>
          </div>
          <p className="hint">
            For Gmail, create an app password in your Google Account under Security. It needs 2-Step Verification. Your
            normal password will not work. The app password is kept in Windows Credential Manager.
          </p>
          <button className="primary" disabled={busy}>Save alerts</button>{' '}
          <button type="button" disabled={busy || !alerts.hasPassword}
            onClick={() => run(() => api('/alerts/test', 'POST'), 'Test email sent. Check your inbox and spam folder.')}>
            Send test email
          </button>
        </>
      )}
      {view}
    </form>
  )
}
