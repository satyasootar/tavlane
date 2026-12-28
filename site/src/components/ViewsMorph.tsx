import { useEffect, useRef, useState, type PointerEvent } from 'react'
import { Calendar, ChartGantt, List, ListFilter, SlidersHorizontal, SquareKanban, Table2 } from 'lucide-react'
import { AgentIcon, type Agent } from './AgentIcon'
import { day as DAY, pull as pulled, TODAY, type End } from '@/lib/board'
import { Bars, BarTag, Ends, endOf, Fit, REDUCED, Ring, useInView, useTabPill, type Status } from './bits'

const VIEWS = [
  ['Board', SquareKanban],
  ['List', List],
  ['Table', Table2],
  ['Calendar', Calendar],
  ['Timeline', ChartGantt],
] as const
type View = (typeof VIEWS)[number][0]
const NEXT = (view: View, step: number) => VIEWS[(VIEWS.findIndex(([name]) => name === view) + step + VIEWS.length) % VIEWS.length][0]

// Days count from Monday 21 December; the window is two weeks.
type Task = {
  id: string
  title: string
  status: Status
  level: number
  label: [string, string]
  module: string
  start: number
  due: number
  agent?: Agent
}
const TASKS: Task[] = [
  { id: 'WEB-4', title: 'Fix the HTTPS redirect loop', status: 'todo', level: 3, label: ['Bug', '#F2665C'], module: 'Launch', start: 3, due: 5 },
  { id: 'WEB-5', title: 'Draft three case studies', status: 'todo', level: 2, label: ['Content', '#4CC3D9'], module: 'Portfolio', start: 9, due: 12 },
  { id: 'WEB-11', title: 'Search across every post', status: 'todo', level: 3, label: ['Design', '#FF8FB1'], module: 'Blog', start: 10, due: 13 },
  { id: 'WEB-12', title: 'Lazy-load images', status: 'todo', level: 1, label: ['Perf', '#F2A25C'], module: 'Launch', start: 8, due: 9 },
  { id: 'WEB-7', title: 'Write the About page', status: 'doing', level: 3, label: ['Content', '#4CC3D9'], module: 'Launch', start: 5, due: 7, agent: 'claude' },
  { id: 'WEB-17', title: 'Redesign the pricing table', status: 'doing', level: 3, label: ['Design', '#FF8FB1'], module: 'Launch', start: 7, due: 10, agent: 'codex' },
  { id: 'WEB-14', title: 'Open Graph images for posts', status: 'review', level: 2, label: ['Design', '#FF8FB1'], module: 'Blog', start: 4, due: 6 },
  { id: 'WEB-20', title: 'Sitemap and robots.txt', status: 'done', level: 2, label: ['Perf', '#F2A25C'], module: 'Launch', start: 1, due: 2 },
  { id: 'WEB-19', title: 'Set up the domain and DNS', status: 'done', level: 1, label: ['Perf', '#F2A25C'], module: 'Launch', start: 0, due: 1 },
]
const NAMES: Record<Status, string> = { todo: 'To Do', doing: 'In Progress', review: 'Review', done: 'Done' }
const PRIORITY = ['None', 'Low', 'Medium', 'High']
const GROUPS: Status[] = ['doing', 'review', 'todo', 'done']
const LANES: Status[] = ['todo', 'doing', 'review', 'done']
const IN = (tasks: Task[], status: Status) => tasks.filter((task) => task.status === status)
const clamp = (n: number, from: number, to: number) => Math.max(from, Math.min(to, n))

const W = 1120
const H = 486
const LANE = 276
const COL = 1104 / 7
const TICK = 1104 / 14

// The same tasks have a place in every view: [x, y, width, height].
// The timeline's rows go by `rows`, so they stay while a bar is in the hand.
function place(view: View, tasks: Task[], task: Task, rows = tasks): [number, number, number, number] {
  switch (view) {
    case 'Board':
      return [14 + LANES.indexOf(task.status) * LANE, 50 + IN(tasks, task.status).indexOf(task) * 88, LANE - 20, 80]
    case 'List':
      return [8, bandAt(tasks, task.status) + 32 + IN(tasks, task.status).indexOf(task) * 34, 1104, 32]
    case 'Table':
      return [8, 46 + tasks.indexOf(task) * 40, 1104, 40]
    case 'Calendar': {
      // A day with many tasks lays them closer, so they stay in it.
      const same = tasks.filter(({ due }) => due === task.due)
      const nth = same.indexOf(task) * Math.min(34, 164 / same.length)
      return [8 + (task.due % 7) * COL + 6, 74 + Math.floor(task.due / 7) * 204 + nth, COL - 12, 30]
    }
    case 'Timeline': {
      const row = [...rows].sort((a, b) => a.start - b.start).findIndex(({ id }) => id === task.id)
      return [...bar(task.start, task.due, 62 + row * 46), 34]
    }
  }
}
const bar = (start: number, due: number, y: number): [number, number, number] => [8 + start * TICK + 3, y, (due - start + 1) * TICK - 6]
const bandAt = (tasks: Task[], status: Status) =>
  GROUPS.slice(0, GROUPS.indexOf(status)).reduce((y, group) => y + 38 + IN(tasks, group).length * 34, 10)

// `by` is how many days it was pulled, and `end` by which end.
type Held = { id: string; x: number; y: number; tilt: number; by: number; end?: End }
// The tasks as they are if the one in the hand is let go where it is now.
function drop(view: View, tasks: Task[], { id, x, y, by, end }: Held): Task[] {
  const task = tasks.find((one) => one.id === id)!
  const others = tasks.filter((one) => one !== task)
  const into = (status: Status, nth: number) => {
    const before = IN(others, status)[Math.max(0, nth)]
    const at = before ? others.indexOf(before) : others.length
    return others.toSpliced(at, 0, { ...task, status, agent: status === task.status ? task.agent : undefined })
  }
  const dated = (start: number, due: number) => tasks.map((one) => (one === task ? { ...task, start, due } : one))
  const long = task.due - task.start
  if (view === 'Board') return into(LANES[clamp(Math.floor((x + LANE / 2 - 14) / LANE), 0, 3)], Math.round((y - 50) / 88))
  if (view === 'List') {
    const group = GROUPS.findLast((one) => y + 16 >= bandAt(others, one)) ?? GROUPS[0]
    return into(group, Math.round((y - bandAt(others, group) - 32) / 34))
  }
  if (view === 'Calendar') {
    const due = clamp(Math.floor((x + COL / 2 - 14) / COL), 0, 6) + 7 * clamp(Math.floor((y + 15 - 38) / 204), 0, 1)
    return dated(Math.max(0, due - long), due)
  }
  const [start, due] = pulled(task.start, task.due, by, 14, end).map(Math.round)
  return dated(start, due)
}

export function ViewsMorph() {
  const [view, setView] = useState<View>('Board')
  const [touched, setTouched] = useState(false)
  const [over, setOver] = useState(false)
  const [saved, setSaved] = useState(TASKS)
  const [held, setHeld] = useState<Held | null>(null)
  const press = useRef<{ id: string; x: number; y: number; at: number[]; lastX: number; zoom: number; end?: End } | null>(null)
  const level = useRef(0)
  const tabs = useTabPill(view)
  const [stage, seen] = useInView<HTMLDivElement>(0.5)

  // Until someone picks a view or a card, they take turns, but not under the pointer.
  useEffect(() => {
    if (touched || over || !seen || REDUCED) return
    const timer = setInterval(() => setView((now) => NEXT(now, 1)), 3200)
    return () => clearInterval(timer)
  }, [touched, over, seen])

  // The page is drawn as if the card were let go already, so the others make room for it.
  const tasks = held ? drop(view, saved, held) : saved
  const down = (e: PointerEvent, id: string, at: number[]) => {
    if (e.button || e.pointerType === 'touch' || view === 'Table') return
    e.currentTarget.setPointerCapture(e.pointerId)
    const zoom = e.currentTarget.parentElement!.getBoundingClientRect().width / W
    press.current = { id, x: e.clientX, y: e.clientY, at, lastX: e.clientX, zoom, end: endOf(e) }
    setTouched(true)
  }
  const pull = (e: PointerEvent) => {
    const now = press.current
    if (!now) return
    const [dx, dy] = [(e.clientX - now.x) / now.zoom, (e.clientY - now.y) / now.zoom]
    if (!held && Math.hypot(dx, dy) < 5) return
    // It leans the way it is pulled, and comes level when it is held still.
    const tilt = view === 'Board' ? clamp((e.clientX - now.lastX) * 0.45, -5, 5) : 0
    now.lastX = e.clientX
    clearTimeout(level.current)
    level.current = window.setTimeout(() => setHeld((last) => last && { ...last, tilt: 0 }), 70)
    setHeld({ id: now.id, x: now.at[0] + dx, y: now.at[1] + dy, tilt, by: dx / TICK, end: now.end })
  }
  const up = (save: boolean) => {
    clearTimeout(level.current)
    press.current = null
    if (save) setSaved(tasks)
    setHeld(null)
  }

  const pick = (next: View) => (setTouched(true), setView(next))

  return (
    <div ref={stage} className="vm slab">
      <div className="vm-bar">
        <div
          ref={tabs}
          className="vm-tabs pill-tabs"
          role="tablist"
          aria-label="Views"
          onKeyDown={(e) => {
            const step = e.key === 'ArrowRight' ? 1 : e.key === 'ArrowLeft' ? -1 : 0
            if (!step) return
            const to = NEXT(view, step)
            pick(to)
            ;(e.currentTarget.querySelector(`[data-view="${to}"]`) as HTMLElement).focus()
          }}
        >
          {VIEWS.map(([name, Icon]) => (
            <button
              key={name}
              type="button"
              role="tab"
              data-view={name}
              aria-selected={view === name}
              tabIndex={view === name ? 0 : -1}
              onClick={() => pick(name)}
            >
              <Icon size={15} /> {name}
            </button>
          ))}
        </div>
        <span>
          <ListFilter size={15} /> Filter
        </span>
        <span>
          <SlidersHorizontal size={15} /> Display
        </span>
      </div>
      <Fit width={W}>
        <div
          className="vm-stage"
          data-view={view}
          data-dragging={held ? '' : undefined}
          style={{ height: H }}
          onPointerEnter={() => setOver(true)}
          onPointerLeave={() => setOver(false)}
          aria-hidden
        >
          <div className="vm-chrome vm-board">
            {LANES.map((lane, i) => (
              <span key={lane} className="vm-lane" style={{ left: 8 + i * LANE, top: 8, width: LANE - 8, height: H - 16 }}>
                <Ring status={lane} size={15} /> {NAMES[lane]} <em>{IN(tasks, lane).length}</em>
              </span>
            ))}
          </div>
          <div className="vm-chrome vm-list">
            {GROUPS.map((group) => (
              <span key={group} className="vm-band" style={{ left: 8, top: bandAt(tasks, group), width: 1104 }}>
                <Ring status={group} size={15} /> {NAMES[group]} <em>{IN(tasks, group).length}</em>
              </span>
            ))}
          </div>
          <div className="vm-chrome vm-table">
            <span className="vm-band vm-head" style={{ left: 8, top: 8, width: 1104 }}>
              <b>Task</b>
              <b>Status</b>
              <b>Priority</b>
              <b>Label</b>
              <b>Module</b>
              <b>Due</b>
            </span>
          </div>
          <div className="vm-chrome vm-calendar">
            {['Mon', 'Tue', 'Wed', 'Thu', 'Fri', 'Sat', 'Sun'].map((day, i) => (
              <span key={day} style={{ left: 8 + i * COL + 10, top: 12 }}>
                {day}
              </span>
            ))}
            {Array.from({ length: 14 }, (_, n) => (
              <i
                key={n}
                className={n === TODAY ? 'vm-today' : ''}
                style={{ left: 8 + (n % 7) * COL, top: 38 + Math.floor(n / 7) * 204, width: COL, height: 204 }}
              >
                {n % 7 === 0 || n === 11 ? DAY(n) : DAY(n).split(' ')[1]}
              </i>
            ))}
          </div>
          <div className="vm-chrome vm-timeline">
            {Array.from({ length: 14 }, (_, n) => (
              <i key={n} className={n % 7 > 4 ? 'vm-weekend' : ''} style={{ left: 8 + n * TICK, top: 8, width: TICK, height: H - 16 }}>
                {n === 0 || n === 11 ? DAY(n) : DAY(n).split(' ')[1]}
              </i>
            ))}
            <u style={{ left: 8 + (TODAY + 0.5) * TICK, top: 34, height: H - 42 }} />
          </div>
          {held && <Slot at={place(view, tasks, tasks.find(({ id }) => id === held.id)!, saved)} />}
          {/* Always in the same order on the page: a card that is moved in it would fall out of the hand. */}
          {TASKS.map(({ id }) => {
            const task = tasks.find((one) => one.id === id)!
            const at = place(view, tasks, task, held ? saved : tasks)
            const mine = held?.id === id
            let [x, y, width, height] = at
            if (mine && view === 'Timeline') {
              const was = saved.find((one) => one.id === id)!
              ;[x, y, width] = bar(...pulled(was.start, was.due, held.by, 14, held.end), y)
            } else if (mine) [x, y] = [held.x, held.y]
            return (
              <div
                key={id}
                className={`vm-task vm-${task.status}${task.agent ? ' vm-held' : ''}${mine ? ' vm-lift' : ''}`}
                style={{ translate: `${x}px ${y}px`, rotate: mine ? `${held.tilt}deg` : undefined, width, height }}
                onPointerDown={(e) => down(e, id, at)}
                onPointerMove={pull}
                onPointerUp={() => up(true)}
                onPointerCancel={() => up(false)}
              >
                <Ring status={task.status} size={14} />
                <span className="vm-id">{task.id}</span>
                <span className="vm-title">{task.title}</span>
                <span className="vm-agent">
                  {task.agent && <AgentIcon name={task.agent} />} {task.agent} is working
                </span>
                <span className="vm-status">
                  <Ring status={task.status} size={14} /> {NAMES[task.status]}
                </span>
                <span className="vm-pri">
                  <Bars level={task.level} /> <span>{PRIORITY[task.level]}</span>
                </span>
                <span className="vm-label">
                  <i style={{ background: task.label[1] }} /> {task.label[0]}
                </span>
                <span className="vm-module">{task.module}</span>
                <span className="vm-due">{DAY(task.due)}</span>
                {view === 'Timeline' && <Ends />}
              </div>
            )
          })}
          {held && view === 'Timeline' && <Tag tasks={tasks} saved={saved} held={held} />}
        </div>
      </Fit>
    </div>
  )
}

// Where the card in the hand will land.
const Slot = ({ at: [x, y, width, height] }: { at: number[] }) => <div className="lb-slot" style={{ translate: `${x}px ${y}px`, width, height }} />
function Tag({ tasks, saved, held }: { tasks: Task[]; saved: Task[]; held: Held }) {
  const task = tasks.find(({ id }) => id === held.id)!
  const [x, y, width] = place('Timeline', tasks, task, saved)
  return <BarTag {...{ x, y, width }} room={W} dates={[task.start, task.due]} end={held.end} />
}
