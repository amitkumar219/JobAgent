# Job Agent

A personal job application agent for one user on one Windows computer.

**Built so far**

1. A password vault, apply rules and an activity log.
2. A profile with resume and saved answers, and an agent that signs in to a **practice** career site, fills the form and
   stops for review.
3. Job search across companies on Greenhouse and Lever, with a match score, and a daily email of new matches.
4. Resume tailoring for one job with Claude, reviewed and approved by the user, then saved as a Word file.
5. Applying on real Greenhouse and Lever forms: the agent fills the form, the user checks it and presses Submit.

**Not built yet:** Workday and other company sites, account creation, and automatic submit.

## Applying

- Click **Apply** next to a job. The agent opens the standard form at `jobs.lever.co` or `job-boards.greenhouse.io`,
  built from the company's feed. It never signs in there.
- The approved tailored resume of that job is used. Without one, the main resume is used and the screen says so.
- It fills only answers from the profile or saved for that exact question. Ticks, sensitive questions and unknown
  questions are left to the user. Lever's location search can refuse automated visitors, so that field may be left too.
- Both sites check for robots when a form is sent, so the user always presses Submit. The agent then notices the
  confirmation page, moves the job to Applied and records it. If it does not notice, click "I applied".
- Only applications sent through the agent count toward its daily limit.
- A job you already applied for, a closed job and the daily limit stop the agent before it opens the form.

## Resume tailoring

- Needs a Claude API key with credit, saved on the Resumes page. Without one, nothing is sent.
- The model is `claude-opus-5-6`, which requires Anthropic to keep requests for 30 days. If a safety check stops a
  request, another Claude model may answer it (`fallbacks`).
- Name, email, phone, links and personal lines such as date of birth are taken out before sending. Employers, places and
  the rest of the resume are sent. The name is found from the Profile page, also with a middle name or in capitals. Use
  "See what will be sent" to check, because an unusual layout can still be missed.
- `ResumeChecker` replaces wording that adds a number, name, skill or stronger claim the resume does not have. It cannot
  catch everything, so a Word file is made only after the user approves the draft.

## Job search

- Companies are checked every 6 hours, and the daily email is sent, only while the app is running.
- Place and excluded words are strict. The score uses title (40), skills (40) and experience (20). Parts left blank are
  not counted. A full listing with none of your skills gets at most 50. It is an estimate, not an ATS score.
- "Remote" jobs that name no country are shown, with a note to check which countries are allowed.
- If a company's feed fails or is suddenly empty, its existing jobs are kept.
- The email password and Claude API key are kept in Windows Credential Manager. "Delete all" on the Vault page removes
  them too.

## Run

Needs the .NET SDK, SQL Server LocalDB, Node.js and Google Chrome. Build the screens once, and again after changing them:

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
- CAPTCHAs, codes, tick boxes and voluntary disclosures are always left to the user.
- The agent never guesses. Salary, legal and personal questions need an answer saved for that exact question.
- A failed login is never retried.
- The API has no login, so keep it on `localhost`.
