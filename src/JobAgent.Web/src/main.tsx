import { StrictMode, useState } from 'react'
import { createRoot } from 'react-dom/client'
import { AccountsPage } from './AccountsPage'
import { ActivityPage } from './ActivityPage'
import { AgentPage } from './AgentPage'
import { JobsPage } from './JobsPage'
import { ProfilePage } from './ProfilePage'
import { QueuePage } from './QueuePage'
import { ResumePage } from './ResumePage'
import { RulesPage } from './RulesPage'
import { SearchPage } from './SearchPage'
import './styles.css'

const names = ['Jobs', 'Queue', 'Resumes', 'Search', 'Agent', 'Profile', 'Vault', 'Rules', 'Activity'] as const
type PageName = (typeof names)[number]

function App() {
  const [current, setCurrent] = useState<PageName>('Jobs')
  const [resumeJob, setResumeJob] = useState<number>()
  const [applyJob, setApplyJob] = useState<number>()
  function openApply(jobId?: number) {
    setApplyJob(jobId)
    setCurrent('Agent')
    window.scrollTo(0, 0)
  }
  function openResume(jobId?: number) {
    setResumeJob(jobId)
    setCurrent('Resumes')
    window.scrollTo(0, 0)
  }
  const page = {
    Jobs: <JobsPage openResume={openResume} openApply={openApply} />,
    Queue: <QueuePage openResume={openResume} openApply={openApply} />,
    Resumes: <ResumePage jobId={resumeJob} openJob={openResume} />,
    Search: <SearchPage />,
    Agent: <AgentPage key={applyJob} jobId={applyJob} openResume={openResume} />,
    Profile: <ProfilePage />,
    Vault: <AccountsPage />,
    Rules: <RulesPage />,
    Activity: <ActivityPage />,
  }[current]
  return (
    <>
      <header>
        <strong>Job Agent</strong>
        <nav aria-label="Main">
          {names.map((name) => (
            <button key={name} aria-current={name === current ? 'page' : undefined}
              onClick={() => (name === 'Resumes' ? openResume() : name === 'Agent' ? openApply() : setCurrent(name))}>
              {name}
            </button>
          ))}
        </nav>
      </header>
      <main>
        {page}
      </main>
    </>
  )
}

createRoot(document.getElementById('root')!).render(
  <StrictMode>
    <App />
  </StrictMode>,
)
