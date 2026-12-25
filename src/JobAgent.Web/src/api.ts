export interface Account {
  id: number
  companyName: string
  site: string
  loginEmail: string
  approvedAt: string
  lastUsedAt: string | null
  registered: boolean
}
export interface Settings {
  autoSubmit: boolean
  minMatchScore: number
  dailyLimit: number
  trustSavedAnswers: boolean
  autoQueue: boolean
  autoTailor: boolean
  autoApprove: boolean
  runQueue: boolean
}
export interface Queue {
  paused: boolean
  message: string
  items: {
    jobId: number
    title: string
    company: string
    score: number | null
    step: 'Ready' | 'NeedsResume' | 'NeedsApproval' | 'NeedsAccount' | 'Blocked' | 'Stopped'
    note: string
  }[]
}
export interface AtsCheck {
  score: number | null
  found: string[]
  missing: string[]
}
export interface Work {
  title: string
  company: string
  location: string
  start: string
  end: string
  current: boolean
  description: string
}
export interface Education {
  school: string
  degree: string
  field: string
  startYear: string
  endYear: string
  grade: string
}
export interface Activity {
  id: number
  at: string
  action: string
  site: string | null
  detail: string | null
}
export interface Decision {
  action: 'Submit' | 'AskUser' | 'Pause' | 'Stop'
  reasons: string[]
}

export interface Profile {
  firstName: string
  lastName: string
  email: string
  phone: string
  city: string
  country: string
  currentTitle: string
  currentCompany: string
  yearsExperience: string
  address: string
  state: string
  postalCode: string
  linkedIn: string
  website: string
  work: Work[]
  education: Education[]
  resumeName: string | null
}
export interface Answer {
  id: number
  question: string
  answer: string
}
export type JobStatus = 'New' | 'Saved' | 'Applied' | 'Hidden'
export interface Job {
  id: number
  title: string
  company: string
  location: string
  url: string
  score: number | null
  reasons: string
  status: JobStatus
  postedAt: string | null
  firstSeenAt: string
  closed: boolean
  queued: boolean
}
export interface Monitor {
  checking: boolean
  message: string
  lastCheckedAt: string | null
}
export interface Search {
  titles: string
  skills: string
  locations: string
  excludeWords: string
  yearsExperience: number | null
  minScore: number
}
export interface Source {
  id: number
  name: string
  enabled: boolean
  lastError: string | null
}
export interface Learning {
  liked: number
  hidden: number
  needed: number
  active: boolean
  quality: number | null
  comparesResume: boolean
}
export interface AppSettings {
  autoStart: boolean
  desktop: boolean
}
export interface Alerts {
  enabled: boolean
  hour: number
  smtpHost: string
  smtpPort: number
  smtpUser: string
  sendTo: string
  hasPassword: boolean
  lastSentOn: string | null
}
export interface AgentState {
  status: 'Idle' | 'Running' | 'NeedsYou' | 'ReadyForReview' | 'Submitted' | 'Stopped'
  message: string
  job: string | null
  fields: AgentField[]
}

/** The kind is empty when no answer can be saved for the field. */
export interface AgentField {
  page: string
  label: string
  status: 'Filled' | 'AlreadyFilled' | 'NeedsYou' | 'LeftEmpty'
  kind: string
  options: string[] | null
}

export interface ApplyPlan {
  jobId: number
  title: string
  company: string
  resumeName: string | null
  tailored: boolean
  problems: string[]
  assisted: boolean
  notes: string[]
  account: { site: string; email: string; saved: boolean; registered: boolean } | null
}
export interface TailoredSummary {
  id: number
  jobId: number
  title: string
  company: string
  createdAt: string
  approved: boolean
}
export interface DraftText {
  id: string
  text: string
  original: string
  useOriginal: boolean
  note: string | null
  newWords: string[]
  edited: string | null
}
export interface JobResume {
  jobId: number
  title: string
  company: string
  url: string
  tailored: {
    id: number
    resumeName: string
    createdAt: string
    approvedAt: string | null
    costUsd: number
    ats: { before: number; after: number } | null
    draft: {
      summary: DraftText | null
      skills: string[]
      sections: { heading: string; entries: { title: string; details: string; bullets: DraftText[] }[] }[]
      requirements: { text: string; mustHave: boolean; evidence: string | null }[]
      leftOut: string[]
      rejected: string[]
      keywordsTotal: number
      keywordsBefore: number
      keywordsAfter: number
    }
  } | null
}

/** Saves a file from the API. A plain link cannot send the header that the API needs. */
export async function download(path: string) {
  const response = await fetch(`/api${path}`, { headers: { 'X-JobAgent': '1' } })
  if (!response.ok) {
    const problem = await response.json().catch(() => undefined)
    throw new Error(problem?.error ?? 'The file could not be made. Please try again.')
  }
  const link = document.createElement('a')
  link.href = URL.createObjectURL(await response.blob())
  link.download = /filename="?([^";]+)/.exec(response.headers.get('Content-Disposition') ?? '')?.[1] ?? 'resume.docx'
  link.click()
  setTimeout(() => URL.revokeObjectURL(link.href), 10000)
}

export async function api<T>(path: string, method = 'GET', body?: unknown): Promise<T> {
  const file = body instanceof Blob
  const type = file ? 'application/octet-stream' : 'application/json'
  const response = await fetch(`/api${path}`, {
    method,
    headers: { 'X-JobAgent': '1', ...(body === undefined ? {} : { 'Content-Type': type }) },
    body: body === undefined ? undefined : file ? body : JSON.stringify(body),
  }).catch(() => {
    throw new Error('The app is not running. Start it and try again.')
  })
  const text = await response.text()
  if (!response.ok) {
    let message = 'Something went wrong. Please try again.'
    try {
      message = JSON.parse(text).error ?? message
    } catch {
      // The server sent no readable message, so the general one is shown.
    }
    throw new Error(message)
  }
  return (text ? JSON.parse(text) : undefined) as T
}

export const messageOf = (error: unknown) => (error instanceof Error ? error.message : String(error))
