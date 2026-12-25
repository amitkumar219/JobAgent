import { useCallback, useEffect, useState, type FormEvent } from 'react'
import { api, messageOf, type Account } from './api'

const empty = { companyName: '', siteUrl: '', loginEmail: '', password: '', approved: false }

export function AccountsPage() {
  const [accounts, setAccounts] = useState<Account[]>()
  const [form, setForm] = useState(empty)
  const [hasAccount, setHasAccount] = useState(false)
  const [changing, setChanging] = useState<{ id: number; password: string }>()
  const [error, setError] = useState('')
  const [busy, setBusy] = useState(false)

  const load = useCallback(() => api<Account[]>('/accounts').then(setAccounts), [])
  useEffect(() => {
    load().catch((e) => setError(messageOf(e)))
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

  function save(event: FormEvent) {
    event.preventDefault()
    void run(async () => {
      await api('/accounts', 'POST', { ...form, password: hasAccount ? form.password : null })
      setForm(empty)
      setHasAccount(false)
    })
  }

  function remove(account: Account) {
    if (confirm(`Delete the saved login for ${account.companyName}? This cannot be undone.`))
      void run(() => api(`/accounts/${account.id}`, 'DELETE'))
  }

  function replace(event: FormEvent) {
    event.preventDefault()
    void run(async () => {
      await api(`/accounts/${changing!.id}/password`, 'PUT', { password: changing!.password })
      setChanging(undefined)
    })
  }

  function removeAll() {
    if (confirm('Delete every saved login and password? This cannot be undone.'))
      void run(() => api('/accounts', 'DELETE'))
  }

  return (
    <>
      <h1>Company logins</h1>
      <p className="hint">
        Passwords are kept in Windows Credential Manager on this computer. They are not stored in the database or shown
        here. To sign in to a company site yourself, use "Forgot your password?" there, then save the new password here with Change password.
      </p>
      {error && <p role="alert">{error}</p>}

      <form className="card" onSubmit={save}>
        <h2>Add a company</h2>
        <div className="grid">
          <label>
            Company name
            <input required maxLength={200} value={form.companyName}
              onChange={(e) => setForm({ ...form, companyName: e.target.value })} />
          </label>
          <label>
            Career site address
            <input required type="url" placeholder="https://company.wd5.myworkdayjobs.com" value={form.siteUrl}
              onChange={(e) => setForm({ ...form, siteUrl: e.target.value })} />
          </label>
          <label>
            Login email
            <input required type="email" autoComplete="off" value={form.loginEmail}
              onChange={(e) => setForm({ ...form, loginEmail: e.target.value })} />
          </label>
          {hasAccount && (
            <label>
              Password for this site
              <input required type="password" autoComplete="new-password" maxLength={256} value={form.password}
                onChange={(e) => setForm({ ...form, password: e.target.value })} />
            </label>
          )}
        </div>
        <label className="check">
          <input type="checkbox" checked={hasAccount}
            onChange={(e) => {
              setHasAccount(e.target.checked)
              setForm({ ...form, password: '' })
            }} />
          I already have an account on this site
        </label>
        {!hasAccount && <p className="hint">A new random password is saved now. The agent creates the account when you first apply there.</p>}
        <label className="check">
          <input required type="checkbox" checked={form.approved}
            onChange={(e) => setForm({ ...form, approved: e.target.checked })} />
          I have read this site's terms and privacy notice, and I allow the agent to use this login there
        </label>
        <button className="primary" disabled={busy}>Save to vault</button>
      </form>

      {accounts?.length === 0 && <p>No companies yet. Add your first one above.</p>}
      {accounts && accounts.length > 0 && (
        <section className="card">
          <div className="row">
            <h2>Saved companies ({accounts.length})</h2>
            <button className="danger" disabled={busy} onClick={removeAll}>Delete all</button>
          </div>
          <ul>
            {accounts.map((a) => (
              <li key={a.id} className="row">
                <div>
                  <strong>{a.companyName}</strong>
                  <div className="hint">{a.site}</div>
                  <div className="hint">
                    {a.loginEmail} · {!a.registered && 'Account not created yet · '} {a.lastUsedAt ? `Last used ${new Date(a.lastUsedAt).toLocaleString()}` : 'Not used yet'}
                  </div>
                  {changing?.id === a.id && (
                    <form className="actions" onSubmit={replace}>
                      <input required type="password" autoComplete="new-password" maxLength={256} aria-label="Your password for this site"
                        placeholder="Your password for this site" value={changing.password}
                        onChange={(e) => setChanging({ id: a.id, password: e.target.value })} />
                      <button className="primary" disabled={busy}>Save</button>
                      <button type="button" onClick={() => setChanging(undefined)}>Cancel</button>
                    </form>
                  )}
                </div>
                <div className="actions">
                  <button disabled={busy} aria-label={`Change password for ${a.companyName}`} onClick={() => setChanging({ id: a.id, password: '' })}>
                    Change password
                  </button>
                  <button className="danger" disabled={busy} aria-label={`Delete ${a.companyName}`} onClick={() => remove(a)}>
                    Delete
                  </button>
                </div>
              </li>
            ))}
          </ul>
        </section>
      )}
    </>
  )
}
