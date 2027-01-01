// What the docs page does by itself: Copy on code, a link on each heading, and the contents that follow the reader.
import { inject } from '@vercel/analytics'

// Counts the visit, as <Analytics /> does on the home page. The privacy page says so (PRIVACY.md, privacy.html).
inject()

const contents = document.querySelector<HTMLDetailsElement>('.contents')!
const small = matchMedia('(max-width: 900px)')
const fold = () => (contents.open = !small.matches)
small.addEventListener('change', fold)
fold()

const said = document.createElement('p')
said.setAttribute('role', 'status')
said.style.cssText = 'position:absolute;width:1px;height:1px;overflow:hidden;clip-path:inset(50%)'
document.body.append(said)

const copy = async (button: HTMLElement, what: () => string | Promise<string>) => {
  const label = button.dataset.label ?? (button.dataset.label = button.textContent!)
  const ok = await Promise.resolve().then(what).then((text) => navigator.clipboard.writeText(text)).then(() => true, () => false)
  said.textContent = button.textContent = ok ? 'Copied' : 'Not copied'
  setTimeout(() => (button.textContent = label), 1600)
}

// Fetched ahead, since a browser lets a page copy only right after the click.
const page = fetch('./docs.md').then((answer) => (answer.ok ? answer.text() : Promise.reject()))
page.catch(() => {})
const whole = document.querySelector<HTMLButtonElement>('#copy-page')!
whole.onclick = () => copy(whole, () => page)

for (const pre of document.querySelectorAll('pre')) {
  const box = document.createElement('div')
  box.className = 'code'
  pre.tabIndex = 0
  pre.replaceWith(box)
  const button = document.createElement('button')
  button.type = 'button'
  button.textContent = 'Copy'
  button.onclick = () => copy(button, () => pre.textContent!)
  box.append(pre, button)
}

const links = new Map<Element, HTMLAnchorElement>()
for (const section of document.querySelectorAll<HTMLElement>('main section')) {
  const link = contents.querySelector<HTMLAnchorElement>(`a[href="#${section.id}"]`)!
  const list = document.createElement('ul')
  for (const heading of section.querySelectorAll<HTMLElement>('h2, h3[id]')) {
    const id = heading.id || section.id
    if (heading.id) {
      const inner = document.createElement('a')
      inner.href = `#${id}`
      inner.textContent = heading.textContent
      const item = document.createElement('li')
      item.append(inner)
      list.append(item)
      links.set(heading, inner)
    } else links.set(section, link)
    const anchor = document.createElement('a')
    anchor.className = 'anchor'
    anchor.href = `#${id}`
    anchor.textContent = '#'
    anchor.setAttribute('aria-label', `Link to ${heading.textContent}`)
    heading.append(anchor)
  }
  if (list.children.length) link.after(list)
}
contents.addEventListener('click', (e) => {
  if (small.matches && (e.target as Element).closest('a')) contents.open = false
})

// The one being read is the last whose top has passed under the bar.
let waiting = false
const mark = () => {
  waiting = false
  const end = innerHeight + scrollY >= document.documentElement.scrollHeight - 2
  let section: Element | undefined
  let heading: Element | undefined
  for (const at of links.keys()) {
    if (!end && at.getBoundingClientRect().top > 140) break
    if (at.tagName === 'SECTION') [section, heading] = [at, undefined]
    else heading = at
  }
  section ??= links.keys().next().value
  for (const [at, link] of links) {
    if (at === section || at === heading) link.setAttribute('aria-current', 'true')
    else link.removeAttribute('aria-current')
  }
}
addEventListener('scroll', () => waiting || ((waiting = true), requestAnimationFrame(mark)), { passive: true })
addEventListener('resize', mark)
mark()
