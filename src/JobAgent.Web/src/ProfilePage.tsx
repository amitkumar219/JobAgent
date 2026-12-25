import { useEffect, useState, type FormEvent } from 'react'
import { api, messageOf, type Answer, type Education, type Profile, type Work } from './api'

const fields: [Exclude<keyof Profile, 'resumeName' | 'work' | 'education'>, string, string][] = [
  ['firstName', 'First name', 'text'],
  ['lastName', 'Last name', 'text'],
  ['email', 'Email', 'email'],
  ['phone', 'Phone', 'tel'],
  ['address', 'Street address', 'text'],
  ['city', 'City', 'text'],
  ['state', 'State', 'text'],
  ['postalCode', 'PIN or postal code', 'text'],
  ['country', 'Country', 'text'],
  ['currentTitle', 'Current job title', 'text'],
  ['currentCompany', 'Current company', 'text'],
  ['yearsExperience', 'Years of experience', 'text'],
  ['linkedIn', 'LinkedIn address', 'text'],
  ['website', 'Website or GitHub address', 'text'],
]
const newWork: Work = { title: '', company: '', location: '', start: '', end: '', current: false, description: '' }
const newEducation: Education = { school: '', degree: '', field: '', startYear: '', endYear: '', grade: '' }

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

  const setWork = (at: number, change: Partial<Work>) =>
    setProfile((p) => p && { ...p, work: p.work.map((w, i) => (i === at ? { ...w, ...change } : w)) })
  const setEducation = (at: number, change: Partial<Education>) =>
    setProfile((p) => p && { ...p, education: p.education.map((x, i) => (i === at ? { ...x, ...change } : x)) })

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
          <form className="card" onSubmit={save}>
            <h2>Work history</h2>
            <p className="hint">Newest first. Used on sites that ask for each job separately, such as Workday.</p>
            {profile.work.map((w, i) => (
              <div key={i} className="entry">
                <div className="grid">
                  <label>Job title<input required maxLength={200} value={w.title} onChange={(e) => setWork(i, { title: e.target.value })} /></label>
                  <label>Company<input required maxLength={200} value={w.company} onChange={(e) => setWork(i, { company: e.target.value })} /></label>
                  <label>Place<input maxLength={200} value={w.location} onChange={(e) => setWork(i, { location: e.target.value })} /></label>
                  <label>From<input required type="month" value={w.start} onChange={(e) => setWork(i, { start: e.target.value })} /></label>
                  {!w.current && <label>To<input required type="month" value={w.end} onChange={(e) => setWork(i, { end: e.target.value })} /></label>}
                </div>
                <label className="check">
                  <input type="checkbox" checked={w.current} onChange={(e) => setWork(i, { current: e.target.checked, end: '' })} />
                  I work here now
                </label>
                <label>What you did<textarea rows={3} maxLength={4000} value={w.description} onChange={(e) => setWork(i, { description: e.target.value })} /></label>
                <button type="button" className="danger" onClick={() => setProfile({ ...profile, work: profile.work.filter((_, x) => x !== i) })}>Remove this job</button>
              </div>
            ))}
            <h2 className="entry">Education</h2>
            {profile.education.map((x, i) => (
              <div key={i} className="entry">
                <div className="grid">
                  <label>School or university<input required maxLength={200} value={x.school} onChange={(e) => setEducation(i, { school: e.target.value })} /></label>
                  <label>Degree<input maxLength={200} value={x.degree} onChange={(e) => setEducation(i, { degree: e.target.value })} /></label>
                  <label>Field of study<input maxLength={200} value={x.field} onChange={(e) => setEducation(i, { field: e.target.value })} /></label>
                  <label>Start year<input inputMode="numeric" pattern="(19|20)[0-9]{2}" title="Four digits, such as 2019" value={x.startYear} onChange={(e) => setEducation(i, { startYear: e.target.value })} /></label>
                  <label>End year<input inputMode="numeric" pattern="(19|20)[0-9]{2}" title="Four digits, such as 2019" value={x.endYear} onChange={(e) => setEducation(i, { endYear: e.target.value })} /></label>
                  <label>Grade<input maxLength={200} value={x.grade} onChange={(e) => setEducation(i, { grade: e.target.value })} /></label>
                </div>
                <button type="button" className="danger" onClick={() => setProfile({ ...profile, education: profile.education.filter((_, y) => y !== i) })}>Remove this degree</button>
              </div>
            ))}
            <div className="actions entry">
              <button type="button" disabled={profile.work.length >= 10} onClick={() => setProfile({ ...profile, work: [...profile.work, newWork] })}>Add a job</button>
              <button type="button" disabled={profile.education.length >= 10} onClick={() => setProfile({ ...profile, education: [...profile.education, newEducation] })}>Add a degree</button>
              <button className="primary">Save history</button>
            </div>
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
          You can answer new questions right on the Agent page, and they are saved here. To add one by hand, copy the question
          as the site writes it, for example "What is your notice period?". Salary, gender and legal questions are filled only
          from an answer saved here. For a box to tick, save its text with the answer Yes. For several choices, separate them
          with commas.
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
