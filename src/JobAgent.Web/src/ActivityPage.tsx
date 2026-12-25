import { useEffect, useState } from 'react'
import { api, messageOf, type Activity } from './api'

export function ActivityPage() {
  const [entries, setEntries] = useState<Activity[]>()
  const [error, setError] = useState('')

  useEffect(() => {
    api<Activity[]>('/activity').then(setEntries).catch((e) => setError(messageOf(e)))
  }, [])

  return (
    <>
      <h1>Activity</h1>
      <p className="hint">Every time a password is saved, used, refused or deleted. Shows the latest 100.</p>
      {error && <p role="alert">{error}</p>}
      {entries?.length === 0 && <p>Nothing yet.</p>}
      {entries && entries.length > 0 && (
        <ul className="card">
          {entries.map((e) => (
            <li key={e.id}>
              <strong>{e.action}</strong> <span className="hint">{new Date(e.at).toLocaleString()}</span>
              <div className="hint">{[e.site, e.detail].filter(Boolean).join(' · ')}</div>
            </li>
          ))}
        </ul>
      )}
    </>
  )
}
