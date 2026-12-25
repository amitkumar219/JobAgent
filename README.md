# Job Agent

A personal job application agent for one user on one Windows computer.

**What it does**

1. Finds jobs at companies on Workday, Greenhouse, Lever, Ashby, SmartRecruiters, Oracle and Amazon, and on company sites
   that publish standard job data. Gives each job a match score. Other jobs can be added by link.
2. Tells the user about new matches with a Windows notification and a daily email. It can start with Windows.
3. Tailors the resume for one job with Claude and shows an estimated ATS score. The user can change the wording, approves it
   and gets a Word or PDF file.
4. Fills in the application. On Workday it signs in with the login from the vault, or creates the account first.
5. Submits by itself only when the user turned that on and every rule is met.
6. Can work through a queue of good matches, one after another. Each automatic part is a separate switch, off by default.

## Applying

- Click **Apply** next to a job. The form address always stays on the job system the company was added with.
- **Other sites** (Oracle, Amazon, company sites, jobs added by link): the agent opens the job page, the user opens the form,
  signs in and clicks Continue, and then the agent fills in what it recognises on each page. It never submits there.
- The approved tailored resume of that job is used. Without one, the main resume is used and the screen says so.
- It fills only answers from the profile or saved for that exact question. A box is ticked only if the user saved an answer
  for exactly its text. Unknown questions can be answered on the Agent page: the answer is saved and filled in at once.
- Work history and education from the Profile page go into the sections of a Workday form. If the site already read them from
  the resume, only empty fields of the same job or school are completed.
- A Windows notification says when the agent needs the user, is ready for review, has sent an application or had to stop.
- **Workday accounts:** the user approves each new account on the Agent page, including the site's terms and privacy
  notice. A random password is saved in the vault before it is typed. If the site wants the email confirmed, the agent
  waits for Continue and then signs in once more. If the email already has an account, save its password on the Vault page.
- **Automatic submit** is off by default. It needs an approved tailored resume, the minimum match, no open question, no
  salary, legal or personal question, a free place in the daily limit and no robot check on the page. A second switch on the
  Rules page also allows such questions when every one was answered from an answer saved for exactly that question.
  Greenhouse, Lever and Ashby have a robot check, so there the user presses Submit.
- After the agent pressed Submit, the job is blocked until the site confirmed it or the user says what happened.
- The agent notices the confirmation page and moves the job to Applied. If it does not, click "I applied".
- Only applications sent through the agent count toward its daily limit, also those the site did not confirm.

## Queue

- Four switches on the Queue page: add new matches from the minimum score, write resume drafts, approve them, open applications.
- Drafts cost money, so the daily limit also counts for them. If Claude fails, the next draft is tried an hour later.
- Automatic approval keeps the user's own wording in every line that has a word the resume does not have.
- "Stop" pauses the queue until the user continues it. An application that ended early stays in the list with the reason.
- A new Workday account is never created by the queue. It waits until the user approves that company.

**Limits of the sites:** robot checks (some Workday sites, SmartRecruiters) are never worked around. The agent waits for
the user. Sites can also refuse frequent visits for a while, and then the page stays empty. Workday changes its pages from
company to company, so watch the first application at each one.
## Resume tailoring

- The free check on a job's resume page compares known skill words on this computer and sends nothing.
- Lines and skills typed by the user are used as typed, without a check.
- Needs a Claude API key with credit, saved on the Resumes page. Without one, nothing is sent.
- The model is `claude-opus-5-6`, which requires Anthropic to keep requests for 30 days. If a safety check stops a
  request, another Claude model may answer it (`fallbacks`).
- Name, email, phone, links and personal lines such as date of birth are taken out before sending. Employers, places and
  the rest of the resume are sent. The name is found from the Profile page, also with a middle name or in capitals. Use
  "See what will be sent" to check, because an unusual layout can still be missed.
- `ResumeChecker` replaces wording that adds a number, name, skill or stronger claim the resume does not have. It cannot
  catch everything, so a Word file is made only after the user approves the draft.

## Job search

- Companies are checked every 6 hours, and alerts are sent, only while the app is running. "Start when I sign in to Windows"
  on the Search page runs it hidden. "Stop Job Agent" on the same page closes it.
- Greenhouse, Lever and Ashby lists are read as a whole. Workday, SmartRecruiters, Oracle and Amazon are searched with the first 5 titles,
  slowly, and up to 20 new jobs are read per company and check. The next check reads more.
- Other company sites are read through their sitemap and the standard `JobPosting` data in their pages, up to 40 pages per
  check. `robots.txt` is followed. Sites that refuse programs are not worked around.
- Place and excluded words are strict. The score uses title (40), skills (40) and experience (20). Parts left blank are
  not counted. A full listing with none of your skills gets at most 50. It is an estimate, not an ATS score.
- Two things then move the score by up to 10 points each, on this computer only: how close the job text is to the resume
  (`ResumeFit`, TF-IDF), and a model trained with ML.NET on jobs the user saved, applied for or hid (`JobTaste`). The model
  needs 10 of each and is used only if it predicts unseen choices well (65% or better).
- "Remote" jobs that name no country are shown, with a note to check which countries are allowed.
- If a company's feed fails or is suddenly empty, its existing jobs are kept.
- The email password and Claude API key are kept in Windows Credential Manager. "Delete all" on the Vault page removes
  them too.

## Run

Needs the .NET SDK, SQL Server LocalDB, Node.js and Google Chrome. The app creates its database, `JobAgentDb`, on the
shared local server `(localdb)\MSSQLLocalDB`. Start the app from your own terminal, not from inside another app, because that
app may keep its own copy of the Windows settings and lock the server. The tests use a separate server, so they cannot
disturb it. Create that one once with `sqllocaldb create JobAgent`. Build the screens once, and again after changing them:

```powershell
npm --prefix src/JobAgent.Web install
npm --prefix src/JobAgent.Web run build
```

Start the app, then open http://localhost:5210

```powershell
dotnet run --project src/JobAgent.Api
```

The database is created and updated on start. The practice career site runs at http://localhost:5211

## Test

```powershell
dotnet test JobAgent.slnx
```

Tests use hidden Chrome, a temporary database and dummy vault entries, and remove them afterwards.

## Database changes

After changing an entity, run `dotnet ef migrations add Name --project src/JobAgent.Infrastructure --startup-project src/JobAgent.Api`.

## Structure

| Folder | Purpose |
|---|---|
| `src/JobAgent.Core` | Job matching, apply rules, answer matching, site address checks, password generator |
| `src/JobAgent.Infrastructure` | SQL Server, Windows Credential Manager, company job feeds and email |
| `src/JobAgent.Agent` | Reads pages, signs in and fills forms with Playwright |
| `src/JobAgent.Api` | Local API and the practice site; also serves the screens |
| `src/JobAgent.Web` | React screens |

## Security rules to keep

- Passwords live only in Windows Credential Manager, never in SQL Server, logs or API responses.
- Get a password only through `VaultService.UseSecretAsync`, which checks the exact site and logs the use.
- Never pass a `LoginSecret` to an AI model or take a screenshot while it is being typed.
- Never show or log a raw browser error from sign-in, because it can contain the typed text.
- CAPTCHAs and codes are always left to the user.
- Tick a box or answer a voluntary or legal question only from an answer saved for exactly that text. Pass such a page, or
  submit after it, only when `TrustSavedAnswers` is on.
- The agent never guesses. Salary, legal and personal questions need an answer saved for that exact question.
- A failed login is never retried, except once after the user confirmed a new account by email.
- Create an account only after the user approved that company, and only once.
- On a site whose form is not known, never press Submit, and use the vault only for an exact saved site.
- Press Submit only through `FormAgent.Decide`, which applies `ApplyRules`. Leave hidden robot traps empty.
- The API has no login, so keep it on `localhost`.
