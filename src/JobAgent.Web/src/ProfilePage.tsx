import { useEffect, useState, type FormEvent } from 'react'
import { api, messageOf, type Answer, type Profile } from './api'

const fields: [Exclude<keyof Profile, 'resumeName'>, string, string][] = [
  ['firstName', 'First name', 'text'],
  ['lastName', 'Last name', 'text'],
  ['email', 'Email', 'email'],
  ['phone', 'Phone', 'tel'],
  ['city', 'City', 'text'],
  ['country', 'Country', 'text'],
  ['currentTitle', 'Current job title', 'text'],
  ['currentCompany', 'Current company', 'text'],
  ['yearsExperience', 'Years of experience', 'text'],
]

export function ProfilePage() {
  const [profile, setProfile] = useState<Profile>()
  const [answers, setAnswers] = useState<Answer[]>([])
  const [entry, setEntry] = useState({ question: '', answer: '' })
  const [note, setNote] = useState('')
  const [error, setError] = useState('')

  useEffect(() => {
    Promise.all([api<Profile>('/profile').then(setProfile), api<Answer[]>('/answers').then(setAnswers)]).catch((e) =>
      setError(messageOf(e)),
    )
  }, [])

  async function run(work: () => Promise<unknown>, done: string) {
    setError('')
    setNote('')
    try {
      await work()
      setNote(done)
    } catch (e) {
      setError(messageOf(e))
    }
  }

  function save(event: FormEvent) {
    event.preventDefault()
    void run(async () => setProfile(await api<Profile>('/profile', 'PUT', profile)), 'Profile saved.')
  }

  function upload(file: File | undefined) {
    if (file)
      void run(async () => {
        const saved = await api<Profile>(`/profile/resume?name=${encodeURIComponent(file.name)}`, 'POST', file)
        setProfile((p) => p && { ...p, resumeName: saved.resumeName })
      }, 'Resume saved.')
  }

  function addAnswer(event: FormEvent) {
    event.preventDefault()
    void run(async () => {
      await api('/answers', 'POST', entry)
      setEntry({ question: '', answer: '' })
      setAnswers(await api<Answer[]>('/answers'))
    }, 'Answer saved.')
  }

  const removeAnswer = (id: number) =>
    void run(async () => {
      await api(`/answers/${id}`, 'DELETE')
      setAnswers(await api<Answer[]>('/answers'))
    }, 'Answer deleted.')

  return (
    <>
      <h1>Your profile</h1>
      <p className="hint">The agent fills forms only with what you save here. Leave anything blank and it will ask you.</p>
      {error && <p role="alert">{error}</p>}
      <p role="status">{note}</p>
      {profile && (
        <>
          <form className="card" onSubmit={save}>
            <h2>Details</h2>
            <div className="grid">
              {fields.map(([key, label, type]) => (
                <label key={key}>
                  {label}
                  <input type={type} maxLength={200} value={profile[key]}
                    onChange={(e) => setProfile({ ...profile, [key]: e.target.value })} />
                </label>
              ))}
            </div>
            <button className="primary">Save details</button>
          </form>
          <section className="card">
            <h2>Resume</h2>
            <p className="hint">{profile.resumeName ? `Saved: ${profile.resumeName}` : 'No resume saved yet.'}</p>
            <label>
              Choose a PDF or Word file, up to 5 MB
              <input type="file" accept=".pdf,.docx" onChange={(e) => upload(e.target.files?.[0])} />
            </label>
          </section>
        </>
      )}
      <section className="card">
        <h2>Saved answers</h2>
        <p className="hint">
          Copy the question as the site writes it, for example "What is your notice period?". Salary, gender and legal
          questions are filled only from an answer saved here.
        </p>
        <form onSubmit={addAnswer}>
          <div className="grid">
            <label>
              Question
              <input required maxLength={400} value={entry.question} onChange={(e) => setEntry({ ...entry, question: e.target.value })} />
            </label>
            <label>
              Your answer
              <input required maxLength={2000} value={entry.answer} onChange={(e) => setEntry({ ...entry, answer: e.target.value })} />
            </label>
          </div>
          <button className="primary">Save answer</button>
        </form>
        <ul>
          {answers.map((a) => (
            <li key={a.id} className="row">
              <div>
                <strong>{a.question}</strong>
                <div className="hint">{a.answer}</div>
              </div>
              <button className="danger" aria-label={`Delete answer: ${a.question}`} onClick={() => removeAnswer(a.id)}>Delete</button>
            </li>
          ))}
        </ul>
      </section>
    </>
  )
}
