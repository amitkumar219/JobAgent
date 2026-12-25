// Describes the current page for FormAgent. It never reads the value of a password field.
() => {
  const clean = (t) => (t ?? '').replace(/\s+/g, ' ').trim()
  const visible = (e) => {
    const box = e.getBoundingClientRect()
    return box.width > 0 && box.height > 0 && getComputedStyle(e).visibility !== 'hidden'
  }
  // Some sites, such as SmartRecruiters, build their controls inside shadow roots.
  const roots = [document]
  for (const root of roots) for (const e of root.querySelectorAll('*')) if (e.shadowRoot) roots.push(e.shadowRoot)
  const all = (selector) => roots.flatMap((r) => [...r.querySelectorAll(selector)])
  const shown = (selector) => all(selector).filter(visible)
  const id = (e) => e.getAttribute('data-automation-id') ?? ''

  // Text of a label without the choices of a control placed inside it.
  const labelText = (e) => {
    if (!e) return ''
    const copy = e.cloneNode(true)
    copy.querySelectorAll('input,select,textarea,button').forEach((c) => c.remove())
    return clean(copy.textContent)
  }
  const byIds = (ids) => clean((ids ?? '').split(/\s+/).map((i) => labelText(roots.map((r) => r.getElementById(i)).find(Boolean))).join(' '))
  // Lever keeps the question beside the control. Its label also holds upload messages, so the question is read first.
  const ashby = (e) => e.closest('fieldset,[class*="field-entry"]')?.querySelector('.ashby-application-form-question-title')
  const question = (e) => labelText(e.closest('.application-question')?.querySelector('.application-label')) || labelText(ashby(e))
  // Ashby shows the star only through a style.
  const starredByStyle = (e) => /(^|\s)_required_/.test(ashby(e)?.className ?? '')
  // Workday wraps each question in a box with its label.
  const wrapper = (e) => e.closest('[data-automation-id^="formField"]')
  const ownLabel = (e) =>
    labelText(e.labels?.[0]) || byIds(e.getAttribute('aria-labelledby')) || clean(e.getAttribute('aria-label')) ||
    labelText(wrapper(e)?.querySelector('label,legend')) || clean(e.placeholder)
  const labelOf = (e) => question(e) || ownLabel(e)
  const plain = (label) => clean(label.replace(/[*✱]/g, ''))
  const starred = (label) => /[*✱]/.test(label)

  // Work history and education: a named group with an Add button and one numbered panel for each job or degree.
  const automation = { work: /^workExperience(-\d+|Section)$/, education: /^education(-\d+|Section)$/ }
  const groupNames = { work: /^(work experience|work history|employment history)( \d+)?$/i, education: /^education( \d+)?$/i }
  const kindOf = (e) => {
    const name = plain(byIds(e.getAttribute('aria-labelledby')) || clean(e.getAttribute('aria-label')) || labelText(e.querySelector(':scope > legend')))
    const kind = Object.keys(groupNames).find((k) => groupNames[k].test(name) || automation[k].test(id(e)))
    return kind && { kind, panel: /\d$/.test(name) || /-\d+$/.test(id(e)) }
  }
  const groupsOf = shown('[role=group],fieldset,[data-automation-id^="workExperience"],[data-automation-id^="education"]').map((e) => ({ e, ...kindOf(e) })).filter((g) => g.kind)
  const sectionList = ['work', 'education'].map((kind) => {
    const box = groupsOf.find((g) => g.kind === kind && !g.panel)?.e
    // One panel can match twice, as a group and as a box with its own name, so only the outer one counts.
    const found = groupsOf.filter((g) => g.kind === kind && g.panel && box?.contains(g.e)).map((g) => g.e)
    return { kind, box, panels: found.filter((p) => !found.some((o) => o !== p && o.contains(p))) }
  }).filter((s) => s.box)
  const placeOf = (e) => {
    for (const s of sectionList) {
      const panel = s.panels.findIndex((p) => p.contains(e))
      if (panel >= 0) return { section: s.kind, panel }
    }
    return {}
  }

  let next = 0
  const mark = (e) => {
    e.setAttribute('data-jobagent', String(next))
    return String(next++)
  }
  all('[data-jobagent]').forEach((e) => e.removeAttribute('data-jobagent'))

  const fields = []
  const add = (e, kind, label, extra) => {
    const required = e.required || e.getAttribute('aria-required') === 'true' || starred(label) || starredByStyle(e)
    const at = placeOf(e)
    const key = (at.section ? `${at.section}${at.panel}:` : '') + (e.id || e.name || label)
    fields.push({ ref: mark(e), kind, id: id(e), key, label: plain(label), required, options: [], ...at, ...extra })
  }
  const skip = ['hidden', 'submit', 'button', 'password', 'image', 'reset', 'radio']
  for (const e of all('input,select,textarea')) {
    if (skip.includes(e.type) || e.disabled || e.readOnly || (e.type !== 'file' && !visible(e))) continue
    // Workday adds a box that people never see and must stay empty.
    if (id(e) === 'beecatcher') continue
    // Helper inputs that the page hides from people, such as the one behind a searchable list.
    if (e.type !== 'file' && e.getAttribute('aria-hidden') === 'true') continue
    if (e.type === 'checkbox') {
      const group = e.closest('fieldset,.application-question')
      const boxes = group ? [...group.querySelectorAll('input[type=checkbox]')].filter(visible) : []
      if (boxes.length < 2) add(e, 'checkbox', labelOf(e), { filled: e.checked })
      else if (boxes[0] === e) {
        add(e, 'checkbox', labelText(group.querySelector('legend')) || labelOf(e), { filled: boxes.some((b) => b.checked), options: boxes.map(ownLabel) })
        const field = fields[fields.length - 1]
        field.optionRefs = boxes.map(mark)
        field.ref = field.optionRefs[0]
      }
    } else if (/^dateSection(Month|Day|Year)-input$/.test(id(e))) {
      // Workday dates have a small box for the month and one for the year.
      const part = id(e).match(/Month|Day|Year/)[0].toLowerCase()
      const label = labelText(wrapper(e)?.querySelector('label,legend'))
      add(e, 'date', `${label} ${part}`, { filled: clean(e.value) !== '' })
    } else if (e.type === 'file') {
      const group = e.closest('[role=group]')
      const label = question(e) || byIds(group?.getAttribute('aria-labelledby')) || ownLabel(e)
      add(e, 'file', label, { filled: e.files.length > 0, required: e.required || starred(label) || starredByStyle(e) || group?.getAttribute('aria-required') === 'true' })
    } else if (e.closest('[data-automation-id="multiSelectContainer"]')) {
      const box = e.closest('[data-automation-id="multiSelectContainer"]')
      add(e, 'search', labelText(wrapper(e)?.querySelector('label,legend')) || labelOf(e), { filled: !!box.querySelector('[data-automation-id="selectedItem"]') })
    } else if (e.getAttribute('role') === 'combobox') {
      const box = e.closest('[class*="control"]')
      add(e, 'combo', labelOf(e), { filled: box ? !!box.querySelector('[class*="single-value"],[class*="multi-value"]') : clean(e.value) !== '' })
    } else if (e.classList.contains('location-input')) add(e, 'place', labelOf(e), { filled: clean(e.value) !== '' })
    else if (e.tagName === 'SELECT')
      add(e, 'select', labelOf(e), { filled: e.value !== '', options: [...e.options].filter((o) => o.value).map((o) => clean(o.text)) })
    else add(e, 'text', labelOf(e), { filled: clean(e.value) !== '' })
  }
  // Workday lists are buttons that open a list of choices.
  for (const e of shown('[data-automation-id^="formField"] button[aria-haspopup="listbox"]')) {
    if (e.disabled) continue
    const label = labelText(wrapper(e).querySelector('label,legend')) || clean(e.getAttribute('aria-label'))
    add(e, 'menu', label, { filled: !/^(select one)?$/i.test(clean(e.innerText)) })
  }
  const groups = new Map()
  for (const e of shown('input[type=radio]')) {
    if (!e.disabled) groups.set(e.name, [...(groups.get(e.name) ?? []), e])
  }
  for (const radios of groups.values()) {
    const group = radios[0].closest('fieldset,[role=radiogroup]')
    const label = labelText(group?.querySelector('legend')) || byIds(group?.getAttribute('aria-labelledby')) || clean(group?.getAttribute('aria-label')) || question(radios[0])
    const options = radios.map(ownLabel)
    fields.push({
      ...placeOf(radios[0]), ref: '', kind: 'radio', id: '', key: radios[0].name, label: plain(label), options, optionRefs: radios.map(mark),
      required: starred(label) || starredByStyle(radios[0]) || radios.some((r) => r.required), filled: radios.some((r) => r.checked),
    })
  }

  const buttons = shown('button,input[type=submit],[role=button]').filter((b) => !b.disabled && b.getAttribute('aria-hidden') !== 'true')
  const buttonText = (b) => clean(b.innerText || b.value || b.getAttribute('aria-label')).toLowerCase()
  const find = (texts, within) => buttons.find((b) => texts.includes(buttonText(b)) && (!within || within.contains(b)))
  const passwords = shown('input[type=password]')
  const loginForm = passwords[0]?.closest('form')
  // The page header can have its own "Sign In" button, so the login form is searched first.
  const signInTexts = ['sign in', 'log in', 'login', 'signin']
  const createTexts = ['create account', 'register', 'sign up', 'create an account']
  const signIn = passwords.length === 1 ? find(signInTexts, loginForm) ?? find(signInTexts) : undefined
  const create = passwords.length > 1 ? find(createTexts, loginForm) ?? find(createTexts) : undefined
  const other = (selector, texts) => shown(selector)[0] ?? shown('button,a').find((b) => texts.includes(buttonText(b)) && !loginForm?.contains(b) && !b.closest('header'))
  const createLink = passwords.length === 1 ? other('[data-automation-id="createAccountLink"]', createTexts) : undefined
  const signInLink = passwords.length > 1 ? other('[data-automation-id="signInLink"]', signInTexts) : undefined
  const submit = buttons.find((b) => buttonText(b).startsWith('submit'))
  const nextButton = find(['next', 'continue', 'save and continue'])
  const userName = shown('[data-automation-id="email"],input[type=email],input[autocomplete=username],input[name*=user i],input[name*=email i]')[0]
  const securityCheck =
    shown('iframe[src*="captcha" i],iframe[title*="captcha" i],iframe[src*="challenges.cloudflare" i]').some((f) => !f.src.includes('size=invisible')) ||
    shown('input[autocomplete="one-time-code"]').length > 0 ||
    // The full-page Cloudflare check, which hides its own frame.
    all('[data-automation-id="cloudflare_error"],#cloudflare_error').length > 0 ||
    (all('input[name="cf-turnstile-response"]').length > 0 && shown('input,select,textarea').length === 0 && !nextButton && !submit)
  // Any robot check, also an invisible one that runs when the form is sent.
  const botCheck =
    all('script[src],iframe[src]').some((e) => /captcha|turnstile|challenges\.cloudflare|arkose|funcaptcha/i.test(e.src)) ||
    all('[name="g-recaptcha-response"],[name="h-captcha-response"],[name="cf-turnstile-response"]').length > 0
  // On Workday the main heading is the job title on every page, so the active step names the page.
  const step = clean(shown('[data-automation-id="progressBarActiveStep"]')[0]?.innerText).replace(/^.*?step \d+ of \d+\s*/i, '')
  const sections = sectionList.map((s) => {
    const add = shown('button,[role=button]').find((b) => s.box.contains(b) && !s.panels.some((p) => p.contains(b)) && !b.disabled &&
      (/^add([- ]button| another)?$/i.test(id(b)) || /^add( another)?$/i.test(clean(b.innerText))))
    return { kind: s.kind, panels: s.panels.length, addRef: add ? mark(add) : null }
  })
  const headings = (selector) => shown(selector).filter((h) => id(h) !== 'jobTitleHeading')

  return JSON.stringify({
    title: step || (all('.ashby-application-form-container').length && clean(shown('h1')[0]?.textContent)) || clean(headings('main h2, h2')[0]?.textContent ?? headings('h1')[0]?.textContent),
    pageTitle: clean(document.title),
    address: location.href,
    fields,
    sections,
    securityCheck,
    botCheck,
    error: clean(shown('[data-automation-id="errorMessage"],[role=alert]').map((e) => e.innerText).join(' ')),
    passwordCount: passwords.length,
    userNameRef: passwords.length && userName ? mark(userName) : null,
    passwordRefs: passwords.map(mark),
    signInRef: signIn ? mark(signIn) : null,
    createRef: create ? mark(create) : null,
    createLinkRef: createLink ? mark(createLink) : null,
    signInLinkRef: signInLink ? mark(signInLink) : null,
    // Where the login form sends the password, when the page says so.
    loginTarget: loginForm?.hasAttribute('action') ? loginForm.action : null,
    nextRef: nextButton ? mark(nextButton) : null,
    hasSubmit: !!submit,
    submitRef: submit ? mark(submit) : null,
    // The site is still reading the uploaded resume.
    busy: shown('.resume-upload-working,[data-automation-id="loading"]').length > 0,
  })
}
