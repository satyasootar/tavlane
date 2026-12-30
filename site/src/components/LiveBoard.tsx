import { useCallback, useEffect, useLayoutEffect, useRef, useState, type CSSProperties, type ReactNode, type RefObject } from 'react'
import { Archive, ChevronsUpDown, Home, Layers, LayoutGrid, Menu, Minus, PanelLeft, Plus, Search, Settings2, Square, SquareCheck, Workflow, X } from 'lucide-react'
import { laneOf, move, next, play, start, TODAY, yours, type Actor, type Board } from '@/lib/board'
import { PROJECTS, type Colors } from '@/lib/projects'
import { fitZoom, REDUCED, useInView, useWidth, type Status } from './bits'
import { ArchivePage, DesignPage, HomePage, ModulesPage, OverviewPage, PACES, progress, SettingsPage, sketch, TaskPanel } from './BoardPages'
import { Pick, useKeyboard, type Desk, type Page } from './BoardParts'
import { Tasks, type View } from './BoardTasks'
import { Composer } from './Composer'

const COLORS: Record<Actor, string> = { claude: '#F2A25C', codex: '#7FE0B5', gemini: '#8AB4F8', you: '#ECE8E1' }
const ACTORS = Object.keys(COLORS) as Actor[]
const PAGES: Record<Page, [string, typeof Home]> = {
  home: ['Home', Home],
  overview: ['Overview', LayoutGrid],
  tasks: ['Tasks', SquareCheck],
  design: ['Design', Workflow],
  modules: ['Modules', Layers],
  settings: ['Settings', Settings2],
  archive: ['Archive', Archive],
}
// With nobody at it for this long, the demo's user approves tasks again.
const AWAY = 25_000

type Props = {
  project: number
  pick: (project: number) => void
  colors: Colors
  paint: (colors: Colors) => void
}

// The hero's board: the project in front, and the other two behind it, of which
// the upper edges show. A click on one brings it to the front.
export function LiveBoard({ project, pick, colors, paint }: Props) {
  const [fit, room] = useWidth()
  const [view, seen] = useInView<HTMLDivElement>(0.25)
  // What was done in a project is still there when it comes back to the front.
  const kept = useRef<Record<number, Board>>({})
  // Someone uses the window: it stops fading out below, and approving is up to them.
  const [used, setUsed] = useState(false)
  const last = useRef(0)
  const touch = () => ((last.current = Date.now()), setUsed(true))
  const [wide, setWide] = useState(false)
  return (
    <div ref={view} className="lb" data-used={used || undefined} data-wide={wide || undefined} onPointerDownCapture={touch} onKeyDownCapture={(e) => e.key !== 'Tab' && touch()}>
      <div ref={fit} />
      {[2, 1].map((back) => {
        const other = (project + back) % PROJECTS.length
        const { name, icon: Icon, colors, black } = PROJECTS[other]
        return (
          <button
            key={back}
            type="button"
            className="lb-behind"
            data-black={black}
            style={{ '--back': back, '--t1': colors[0], '--t2': colors[1], '--t3': colors[3] } as CSSProperties}
            aria-label={`Show the project ${name}`}
            onClick={() => pick(other)}
          >
            <Icon size={13} /> {name}
          </button>
        )
      })}
      <Front key={project} {...{ project, pick, colors, paint, room, seen, kept, last, used, wide, setWide }} />
    </div>
  )
}

// The app's window, small but working: every page shows the one board, which the
// agents and the person at the page change together.
function Front({
  project: index,
  pick,
  colors,
  paint,
  room,
  seen,
  kept,
  last,
  used,
  wide,
  setWide,
}: Props & {
  room: number
  seen: boolean
  kept: RefObject<Record<number, Board>>
  last: RefObject<number>
  used: boolean
  wide: boolean
  setWide: (wide: boolean) => void
}) {
  const project = PROJECTS[index]
  const [board, setBoard] = useState(() => kept.current[index] ?? start(project))
  const [page, setPage] = useState<Page>('tasks')
  const [view, setView] = useState<View>('Board')
  const [filter, setFilter] = useState('')
  const [off, setOff] = useState<string[]>([])
  const [openId, setOpen] = useState<string | null>(null)
  const [side, setSide] = useState(true)
  const [small, setSmall] = useState(false)
  const [finding, setFinding] = useState(false)
  const [pace, setPace] = useState<number>(PACES[1][1])
  const [draw, setDraw] = useState(() => sketch(project))
  // New task: it writes by itself until someone uses the window.
  const [writing, setWriting] = useState<{ lane?: Status; module?: string; n: number } | null>(used ? null : { n: 0 })
  const demo = writing?.n === 0
  const held = useRef<string | null>(null)
  const latest = useRef(board)
  latest.current = board
  useEffect(() => void (kept.current[index] = board), [board, index, kept])

  // A narrow page shows the window without its sidebar, and what is for reading at a readable size.
  const narrow = room > 0 && room < 760
  const reading = page !== 'tasks' || view === 'List' || !!openId
  const width = narrow ? (reading ? 430 : 1008) : 1240
  const zoom = fitZoom(room, width)
  const sided = side && !narrow

  const change = useCallback((to: (board: Board) => Board) => setBoard(to), [])
  const compose = (lane?: Status, module?: string) => {
    setOpen(null)
    setWriting({ lane, module, n: (writing?.n ?? 0) + 1 })
  }
  const find = () => (setWriting(null), setFinding(true))
  const desk: Desk = {
    project,
    board,
    change,
    compose,
    open: (id) => {
      setOpen(id)
      if (id) setWriting(null)
    },
    go: (to, only = '') => {
      setPage(to)
      setFilter(only)
      setOpen(null)
      setWriting(null)
    },
  }

  useEffect(() => {
    if (!seen || REDUCED) return
    let timer = 0
    const act = () => {
      const alone = Date.now() - last.current > AWAY
      const step = next(latest.current, alone, project.adds, held.current)
      timer = window.setTimeout(act, 750 + pace)
      if (!step) return
      const from = laneOf(latest.current, step.id)
      // First the pointer goes to the card, then they move together.
      setBoard((now) => ({ ...now, lifted: null, follow: { ...now.follow, you: null, [step.actor]: step.add ? null : step.id } }))
      clearTimeout(timer)
      timer = window.setTimeout(() => {
        // Unless the person did something with it meanwhile.
        const same = (now: Board) => laneOf(now, step.id) === from && held.current !== step.id && (step.to !== 'review' || now.holder[step.id] === step.actor)
        setBoard((now) => (same(now) ? play(now, step) : now))
        timer = window.setTimeout(act, pace)
      }, 750)
    }
    timer = window.setTimeout(act, 900)
    return () => clearTimeout(timer)
  }, [seen, pace, project, last])

  // An open task may leave the board (a demo task, or one that is archived).
  const shown = openId && laneOf(board, openId) ? openId : null
  const open = board.lanes.todo.length + board.lanes.doing.length + board.lanes.review.length
  const Icon = project.icon
  const row = (to: Page, count?: ReactNode, className = '') => {
    const [name, Glyph] = PAGES[to]
    return (
      <button type="button" className={`lb-row ${className}`} aria-current={page === to ? 'page' : undefined} onClick={() => desk.go(to)}>
        <Glyph size={15} /> {name} {count !== undefined && <b>{count}</b>}
      </button>
    )
  }
  const icon = (to: Page) => {
    const [name, Glyph] = PAGES[to]
    return (
      <button type="button" aria-label={name} title={name} aria-current={page === to ? 'page' : undefined} onClick={() => desk.go(to)}>
        <Glyph size={15} />
      </button>
    )
  }
  return (
    <>
      <div className="fit">
        <div
          className={`lb-window slab${narrow ? ' lb-narrow' : ''}`}
          role="group"
          aria-label="Tavlane, a working demo"
          data-black={(project.black && colors === project.colors) || undefined}
          data-side={sided || undefined}
          data-small={small || undefined}
          style={{ width, zoom, height: small ? 41 : narrow ? 480 / zoom : 740 }}
          onKeyDown={(e) => {
            if (e.key !== 'Escape') return
            if (finding) setFinding(false)
            else setOpen(null)
          }}
        >
          {sided && (
            <aside className="lb-side">
              <div className="lb-project">
                <span className="lb-tile">
                  <Icon size={13} />
                </span>
                <Pick
                  className="lb-switch"
                  label="Switch project"
                  items={PROJECTS.map(({ name, icon: Glyph }, i) => ({ name, icon: <Glyph size={14} />, on: i === index, run: () => pick(i) }))}
                >
                  {project.name} <ChevronsUpDown size={13} />
                </Pick>
                <button type="button" aria-label="Search" title="Search" onClick={find}>
                  <Search size={15} />
                </button>
              </div>
              <button type="button" className="lb-new" onClick={() => compose()}>
                <Plus size={14} /> New task
              </button>
              {row('home', board.lanes.review.length || undefined)}
              {row('overview', undefined, 'lb-gap')}
              {row('tasks', open)}
              {row('design', 1)}
              {row('modules')}
              <div className="lb-head">Modules</div>
              {project.modules.map(([name]) => {
                const part = Math.round(100 * progress(project, board, name).part)
                return (
                  <button key={name} type="button" className="lb-row" aria-pressed={filter === name} onClick={() => desk.go('tasks', filter === name ? '' : name)}>
                    <svg className="lb-part" width="16" height="16" viewBox="0 0 16 16" aria-hidden>
                      <circle cx="8" cy="8" r="6.5" />
                      <circle cx="8" cy="8" r="6.5" pathLength="100" strokeDasharray={`${part} 100`} />
                    </svg>
                    {name} <b>{part}%</b>
                  </button>
                )
              })}
              <div className="lb-foot">
                {icon('settings')}
                {icon('archive')}
                <button type="button" aria-label="Hide the sidebar" title="Hide the sidebar" onClick={() => setSide(false)}>
                  <PanelLeft size={15} />
                </button>
              </div>
            </aside>
          )}
          <div className="lb-main">
            <div className="lb-strip">
              <Pick
                label="Menu"
                items={[
                  { name: 'New task', icon: <Plus size={14} />, run: () => compose() },
                  { name: 'Search', icon: <Search size={14} />, run: find },
                  null,
                  ...(Object.keys(PAGES) as Page[]).map((to) => {
                    const [name, Glyph] = PAGES[to]
                    return { name, icon: <Glyph size={14} />, on: page === to, run: () => desk.go(to) }
                  }),
                  ...(narrow ? [] : [null, { name: side ? 'Hide the sidebar' : 'Show the sidebar', icon: <PanelLeft size={14} />, run: () => setSide(!side) }]),
                ]}
              >
                <Menu size={15} />
              </Pick>
              <button type="button" onClick={() => desk.go('overview')}>
                {project.name}
              </button>
              <span>›</span> <b>{PAGES[page][0]}</b>
              <i>
                <button type="button" aria-label={small ? 'Open the window' : 'Minimise'} title={small ? 'Open' : 'Minimise'} onClick={() => (setWriting(null), setSmall(!small))}>
                  <Minus size={14} />
                </button>
                {!narrow && (
                  <button type="button" aria-label={wide ? 'Smaller window' : 'Larger window'} title={wide ? 'Smaller' : 'Larger'} onClick={() => setWide(!wide)}>
                    <Square size={11} />
                  </button>
                )}
                <button type="button" aria-label="Close, and show the next project" title="Next project" onClick={() => pick((index + 1) % PROJECTS.length)}>
                  <X size={15} />
                </button>
              </i>
            </div>
            <Pointers board={board} hidden={off.includes('Agent pointers')}>
              {/* A page comes in anew; the views of the tasks are one page. */}
              <div className="lb-view" key={page}>
                {page === 'tasks' && (
                  <Tasks
                    {...{ desk, view, filter, setFilter, off, setOff, zoom, held }}
                    setView={(to) => (setView(to), setOpen(null), to === 'Board' || setWriting(null))}
                    width={(narrow ? width : 1240 - (side ? 236 : 0)) - 33}
                  />
                )}
                {page === 'home' && <HomePage desk={desk} />}
                {page === 'overview' && <OverviewPage desk={desk} />}
                {page === 'modules' && <ModulesPage desk={desk} />}
                {page === 'design' && <DesignPage {...{ desk, seen, zoom, draw, setDraw }} />}
                {page === 'archive' && <ArchivePage desk={desk} />}
                {page === 'settings' && (
                  <SettingsPage
                    {...{ desk, colors, paint, pace, setPace }}
                    pointers={!off.includes('Agent pointers')}
                    setPointers={(on) => setOff(on ? off.filter((name) => name !== 'Agent pointers') : [...off, 'Agent pointers'])}
                    reset={() => (setBoard(start(project)), setDraw(sketch(project)), paint(project.colors))}
                  />
                )}
              </div>
              {shown && <TaskPanel key={shown} desk={desk} id={shown} />}
              {finding && <Find desk={desk} close={() => setFinding(false)} />}
            </Pointers>
          </div>
        </div>
      </div>
      {writing && !small && (
        <Composer
          key={demo ? 0 : writing.n}
          desk={desk}
          demo={demo}
          first={{ lane: writing.lane, module: writing.module }}
          use={() => compose()}
          close={() => setWriting(null)}
        />
      )}
    </>
  )
}

// Each agent's pointer stands at the task it is on, wherever the page shows it: at
// an element that says it is the agent's, else at its task. Nowhere, and it is gone.
function Pointers({ board, hidden, children }: { board: Board; hidden: boolean; children: ReactNode }) {
  const body = useRef<HTMLDivElement>(null)
  const place = () => {
    const root = body.current!
    for (const actor of ACTORS) {
      const pointer = root.querySelector<HTMLElement>(`:scope > [data-pointer="${actor}"]`)!
      const id = board.follow[actor]
      const at = root.querySelectorAll<HTMLElement>(`[data-agent="${actor}"]`)
      // The panel lies over the page and comes later, so the last one counts.
      const target = at[at.length - 1] ?? (id && root.querySelector<HTMLElement>(`[data-task="${id}"]`))
      if (!target || hidden) {
        pointer.dataset.off = ''
        continue
      }
      let [x, y] = [Math.min(target.offsetWidth - 64, 420), Math.max(target.offsetHeight - 26, 8)]
      for (let node: HTMLElement | null = target; node && node !== root; node = node.offsetParent as HTMLElement | null) {
        // Cards are placed by their translation, which offsets leave out.
        const [tx = 0, ty = 0] = node.style.translate.split(' ').map((part) => parseFloat(part) || 0)
        x += node.offsetLeft + tx - (node === target ? 0 : node.scrollLeft)
        y += node.offsetTop + ty - (node === target ? 0 : node.scrollTop)
      }
      pointer.style.translate = `${x}px ${y}px`
      if (y > 0 && y < root.offsetHeight - 24) delete pointer.dataset.off
      else pointer.dataset.off = ''
    }
  }
  useLayoutEffect(place)
  return (
    <div ref={body} className="lb-page" onScrollCapture={place}>
      {children}
      {ACTORS.map((actor) => (
        <div key={actor} className="lb-actor" data-pointer={actor} data-off="" aria-hidden>
          <svg width="18" height="20" viewBox="0 0 18 20">
            <path d="M2 1.5l13.5 8-6 1.7-2.6 6.3z" fill={COLORS[actor]} stroke="#07090E" strokeWidth="1.2" strokeLinejoin="round" />
          </svg>
          <b style={{ background: COLORS[actor] }}>{actor}</b>
        </div>
      ))}
    </div>
  )
}

function Find({ desk, close }: { desk: Desk; close: () => void }) {
  const { board, open, go, change } = desk
  const [text, setText] = useState('')
  const field = useKeyboard<HTMLInputElement>()
  const words = text.toLowerCase().split(/\s+/).filter(Boolean)
  const has = (name: string) => words.every((word) => name.toLowerCase().includes(word))
  const urgent = Object.values(board.tasks).filter((task) => laneOf(board, task.id) && (words.length || (task.due ?? 99) <= TODAY + 3))
  const waits = board.lanes.review[0]
  const found = [
    ...urgent.filter((task) => has(`${task.id} ${task.title} ${task.module} ${task.label?.[0] ?? ''}`)).map((task) => ({ key: task.id, name: task.title, hint: task.id, run: () => open(task.id) })),
    ...(waits ? [{ key: 'approve', name: `Approve ${waits}`, hint: 'Command', run: () => change((now) => (laneOf(now, waits) === 'review' ? yours(move(now, 'you', waits, 'done'), waits) : now)) }] : []),
    ...(Object.keys(PAGES) as Page[]).map((page) => ({ key: page, name: `Go to ${PAGES[page][0]}`, hint: 'Page', run: () => go(page) })),
  ].filter(({ key, name }) => laneOf(board, key) || has(name)).slice(0, 8)
  const run = (to?: () => void) => to && (close(), to())
  return (
    <div className="lb-find" onPointerDown={(e) => e.target === e.currentTarget && close()}>
      <form role="search" onSubmit={(e) => (e.preventDefault(), run(found[0]?.run))}>
        <label>
          <Search size={15} />
          <input ref={field} aria-label="Search tasks and pages" placeholder="Search tasks and pages" value={text} onChange={(e) => setText(e.target.value)} />
        </label>
        {found.map(({ key, name, hint, run: to }) => (
          <button key={key} type="button" onClick={() => run(to)}>
            <span>{name}</span> <small>{hint}</small>
          </button>
        ))}
        {!found.length && <p>Nothing has these words.</p>}
      </form>
    </div>
  )
}
