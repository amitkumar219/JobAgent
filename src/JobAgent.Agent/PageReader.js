// Describes the current page for FormAgent. It never reads the value of a password field.
() => {
  const clean = (t) => (t ?? '').replace(/\s+/g, ' ').trim()
  const visible = (e) => {
    const box = e.getBoundingClientRect()
    return box.width > 0 && box.height > 0 && getComputedStyle(e).visibility !== 'hidden'
  }
  const all = (selector) => [...document.querySelectorAll(selector)]
  const shown = (selector) => all(selector).filter(visible)
  const id = (e) => e.getAttribute('data-automation-id') ?? ''

  // Text of a label without the choices of a control placed inside it.
  const labelText = (e) => {
    if (!e) return ''
    const copy = e.cloneNode(true)
    copy.querySelectorAll('input,select,textarea,button').forEach((c) => c.remove())
    return clean(copy.textContent)
  }
  const byIds = (ids) => clean((ids ?? '').split(/\s+/).map((i) => labelText(document.getElementById(i))).join(' '))
  // Lever keeps the question beside the control. Its label also holds upload messages, so the question is read first.
  const question = (e) => labelText(e.closest('.application-question')?.querySelector('.application-label'))
  const ownLabel = (e) =>
    labelText(e.labels?.[0]) || byIds(e.getAttribute('aria-labelledby')) || clean(e.getAttribute('aria-label')) ||
    labelText(e.closest('[data-automation-id^="formField"]')?.querySelector('label')) || clean(e.placeholder)
  const labelOf = (e) => question(e) || ownLabel(e)
  const plain = (label) => clean(label.replace(/[*✱]/g, ''))
  const starred = (label) => /[*✱]/.test(label)

  let next = 0
  const mark = (e) => {
    e.setAttribute('data-jobagent', String(next))
    return String(next++)
  }
  all('[data-jobagent]').forEach((e) => e.removeAttribute('data-jobagent'))

  const fields = []
  const add = (e, kind, label, extra) => {
    const required = e.required || e.getAttribute('aria-required') === 'true' || starred(label)
    fields.push({ ref: mark(e), kind, id: id(e), key: e.id || e.name || label, label: plain(label), required, options: [], ...extra })
  }
  const skip = ['hidden', 'submit', 'button', 'password', 'image', 'reset', 'radio']
  for (const e of all('input,select,textarea')) {
    if (skip.includes(e.type) || e.disabled || e.readOnly || (e.type !== 'file' && !visible(e))) continue
    // Helper inputs that the page hides from people, such as the one behind a searchable list.
    if (e.type !== 'file' && e.getAttribute('aria-hidden') === 'true') continue
    if (e.type === 'checkbox') {
      const group = e.closest('fieldset,.application-question')
      const boxes = group ? [...group.querySelectorAll('input[type=checkbox]')].filter(visible) : []
      if (boxes.length < 2) add(e, 'checkbox', labelOf(e), { filled: e.checked })
      else if (boxes[0] === e) add(e, 'checkbox', labelText(group.querySelector('legend')) || labelOf(e), { filled: boxes.some((b) => b.checked) })
    } else if (e.type === 'file') {
      const group = e.closest('[role=group]')
      const label = question(e) || byIds(group?.getAttribute('aria-labelledby')) || ownLabel(e)
      add(e, 'file', label, { filled: e.files.length > 0, required: e.required || starred(label) || group?.getAttribute('aria-required') === 'true' })
    } else if (e.getAttribute('role') === 'combobox') {
      const box = e.closest('[class*="control"]')
      add(e, 'combo', labelOf(e), { filled: !!box?.querySelector('[class*="single-value"],[class*="multi-value"]') })
    } else if (e.classList.contains('location-input')) add(e, 'place', labelOf(e), { filled: clean(e.value) !== '' })
    else if (e.tagName === 'SELECT')
      add(e, 'select', labelOf(e), { filled: e.value !== '', options: [...e.options].filter((o) => o.value).map((o) => clean(o.text)) })
    else add(e, 'text', labelOf(e), { filled: clean(e.value) !== '' })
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
      ref: '', kind: 'radio', id: '', key: radios[0].name, label: plain(label), options, optionRefs: radios.map(mark),
      required: starred(label) || radios.some((r) => r.required), filled: radios.some((r) => r.checked),
    })
  }

  const buttons = shown('button,input[type=submit],[role=button]').filter((b) => !b.disabled)
  const buttonText = (b) => clean(b.innerText || b.value || b.getAttribute('aria-label')).toLowerCase()
  const find = (texts) => buttons.find((b) => texts.includes(buttonText(b)))
  const passwords = shown('input[type=password]')
  const loginForm = passwords[0]?.closest('form')
  const signIn = passwords.length ? find(['sign in', 'log in', 'login', 'signin']) : undefined
  const nextButton = find(['next', 'continue', 'save and continue'])
  const userName = shown('[data-automation-id="email"],input[type=email],input[autocomplete=username],input[name*=user i],input[name*=email i]')[0]
  const securityCheck =
    shown('iframe[src*="captcha" i],iframe[title*="captcha" i],iframe[src*="challenges.cloudflare" i]').some((f) => !f.src.includes('size=invisible')) ||
    shown('input[autocomplete="one-time-code"]').length > 0

  return JSON.stringify({
    title: clean(shown('main h2, h2')[0]?.textContent ?? shown('h1')[0]?.textContent),
    address: location.href,
    fields,
    securityCheck,
    passwordCount: passwords.length,
    userNameRef: passwords.length && userName ? mark(userName) : null,
    passwordRef: passwords.length ? mark(passwords[0]) : null,
    signInRef: signIn ? mark(signIn) : null,
    // Where the login form sends the password, when the page says so.
    loginTarget: loginForm?.hasAttribute('action') ? loginForm.action : null,
    nextRef: nextButton ? mark(nextButton) : null,
    hasSubmit: buttons.some((b) => buttonText(b).startsWith('submit')),
    // The site is still reading the uploaded resume.
    busy: shown('.resume-upload-working').length > 0,
  })
}
