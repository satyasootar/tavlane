import { useRef, useState, type PointerEvent, type RefObject } from 'react'
import { Bug, Calendar, ChartGantt, Ellipsis, List, ListFilter, Minimize2, Plus, SlidersHorizontal, SquareKanban, Table2, X } from 'lucide-react'
import { day, edit, laneOf, LANES, move, NAMES, PRIORITY, pull, TODAY, yours, type Board, type End, type Task } from '@/lib/board'
import { AgentIcon } from './AgentIcon'
import { Bars, BarTag, Ends, endOf, Ring, useTabPill, type Status } from './bits'
import { dueText, late, Pick, RingButton, steps, tone, type Desk } from './BoardParts'

const VIEWS = [
  ['Board', SquareKanban],
  ['List', List],
  ['Table', Table2],
  ['Calendar', Calendar],
  ['Timeline', ChartGantt],
] as const
export type View = (typeof VIEWS)[number][0]
const GROUPS: Status[] = ['doing', 'review', 'todo', 'done']
const COLUMNS = ['Task', 'Status', 'Priority', 'Label', 'Module', 'Due'] as const
type Column = (typeof COLUMNS)[number]
type Sort = { by: Column; down: boolean } | null
export const FACTS = ['Priority', 'Label', 'Module', 'Due date', 'Agent pointers'] as const

const CARD = 232
const LANE = 246
const DAYS = 21
const WEEK = 168

const lines = (task: Task) => (task.title.length > 30 ? 2 : 1)
const height = (board: Board, id: string) => 45 + 19 * lines(board.tasks[id]) + (board.holder[id] || board.by[id] ? 31 : 24)
const starts = (task: Task) => Math.min(task.due!, task.start ?? Math.max(0, task.due! - 3 - (task.level % 2)))
export const passes = (filter: string, board: Board, id: string) => {
  const task = board.tasks[id]
  if (filter === 'Held by an agent') return !!board.holder[id]
  if (filter === 'Late or today') return task.due !== undefined && task.due <= TODAY
  if (filter === 'High priority') return task.level === 3
  return !filter || task.module === filter
}

function sorted(board: Board, ids: string[], sort: Sort) {
  if (!sort) return ids
  const value = (id: string): string | number => {
    const task = board.tasks[id]
    switch (sort.by) {
      case 'Task':
        return +id.split('-')[1]
      case 'Status':
        return LANES.indexOf(laneOf(board, id)!)
      case 'Priority':
        return -task.level
      case 'Label':
        return task.label?.[0] ?? '~'
      case 'Module':
        return task.module
      case 'Due':
        return task.due ?? 99
    }
  }
  const way = sort.down ? -1 : 1
  return [...ids].sort((a, b) => (value(a) < value(b) ? -way : value(a) > value(b) ? way : 0))
}

type Place = [x: number, y: number, width: number, height: number]
type Head = { status: Status; x: number; y: number; count: number }
// Where every task is in a view. The same card has a place in each, so it travels
// from one to the next.
function layout(view: View, board: Board, shown: (id: string) => boolean, width: number, folded: Status[], sort: Sort, order = board) {
  const at = new Map<string, Place>()
  const heads: Head[] = []
  const of = (lane: Status) => board.lanes[lane].filter(shown)
  let tall = 0
  if (view === 'Board') {
    let x = 0
    for (const lane of LANES) {
      const fold = folded.includes(lane)
      heads.push({ status: lane, x, y: 0, count: of(lane).length })
      let y = 40
      if (!fold) for (const id of of(lane)) (at.set(id, [x, y, CARD, height(board, id)]), (y += height(board, id) + 9))
      tall = Math.max(tall, y)
      x += fold ? 54 : LANE
    }
  } else if (view === 'List') {
    for (const lane of GROUPS) {
      heads.push({ status: lane, x: 0, y: tall, count: of(lane).length })
      tall += 34
      for (const id of of(lane)) (at.set(id, [0, tall, width, 36]), (tall += 36))
      tall += 6
    }
  } else {
    const ids = GROUPS.flatMap(of)
    const dated = ids.filter((id) => (board.tasks[id].due ?? DAYS) < DAYS)
    const loose = ids.filter((id) => !dated.includes(id))
    if (view === 'Table') {
      sorted(board, ids, sort).forEach((id, i) => at.set(id, [0, 36 + i * 38, width, 38]))
      tall = 36 + ids.length * 38
    } else if (view === 'Calendar') {
      const column = width / 7
      const count: Record<number, number> = {}
      for (const id of dated) {
        const due = board.tasks[id].due!
        const n = (count[due] = (count[due] ?? 0) + 1)
        at.set(id, [(due % 7) * column + 5, 28 + Math.floor(due / 7) * WEEK + n * 28, column - 10, 25])
      }
      loose.forEach((id, i) => at.set(id, [(i % 7) * column + 5, 28 + 3 * WEEK + 30 + Math.floor(i / 7) * 30, column - 10, 25]))
      tall = 28 + 3 * WEEK + 60
    } else {
      const tick = width / DAYS
      const rows = [...dated].sort((a, b) => starts(order.tasks[a]) - starts(order.tasks[b]))
      rows.forEach((id, i) => {
        const task = board.tasks[id]
        at.set(id, [...bar(starts(task), task.due!, tick, 40 + i * 38), 31])
      })
      loose.forEach((id, i) => at.set(id, [2 + i * 190, 40 + rows.length * 38 + 34, 180, 31]))
      tall = 40 + rows.length * 38 + 78
    }
  }
  return { at, heads, tall }
}

const bar = (start: number, due: number, tick: number, y: number): [number, number, number] => [start * tick + 2, y, (due - start + 1) * tick - 4]

// On the Timeline `by` is how many days it was pulled, and `end` by which end.
type Held = { id: string; x: number; y: number; from: Place; tilt: number; by: number; end?: End }

export function Tasks({
  desk,
  view,
  setView,
  filter,
  setFilter,
  off,
  setOff,
  width,
  zoom,
  held,
}: {
  desk: Desk
  view: View
  setView: (view: View) => void
  filter: string
  setFilter: (filter: string) => void
  off: string[]
  setOff: (off: string[]) => void
  width: number
  zoom: number
  // The card in the person's hand, which agents leave alone.
  held: RefObject<string | null>
}) {
  const { project, board, change, open, compose } = desk
  const tabs = useTabPill(view)
  const [folded, setFolded] = useState<Status[]>([])
  const [sort, setSort] = useState<Sort>(null)
  const [drag, setDrag] = useState<Held | null>(null)
  const press = useRef<{ id: string; x: number; y: number; at: Place; lastX: number; moved: boolean; end?: End } | null>(null)
  const level = useRef(0)
  const shown = (id: string) => passes(filter, board, id)
  const fold = (lane: Status) => setFolded(folded.includes(lane) ? folded.filter((other) => other !== lane) : [...folded, lane])

  // The board as it would be if the card were let go here. The page is drawn from it
  // while the card is in the air: the others make room, and the counts are right.
  const drop = (now: Board, { id, x, y, from, by, end }: Held): Board => {
    const middle = y + from[3] / 2
    if (view === 'Board') {
      const lefts = layout(view, now, shown, width, folded, null).heads
      const lane = (lefts.findLast((head) => x + CARD / 2 >= head.x - 7) ?? lefts[0]).status
      const others = now.lanes[lane].filter((other) => other !== id)
      let top = 40
      const before = others.filter(shown).find((other) => {
        const half = top + height(now, other) / 2
        top += height(now, other) + 9
        return middle < half
      })
      return move(now, 'you', id, lane, before ? others.indexOf(before) : others.length)
    }
    const task = now.tasks[id]
    if (view === 'Calendar') {
      const column = Math.min(6, Math.max(0, Math.floor((x + from[2] / 2) / (width / 7))))
      const row = Math.floor((middle - 28) / WEEK)
      const due = row > 2 ? undefined : Math.max(0, row) * 7 + column
      // The bar on the Timeline goes along, as long as it was.
      const long = task.start === undefined || task.due === undefined ? undefined : task.due - starts(task)
      return edit(now, id, { due, start: due === undefined || long === undefined ? undefined : Math.max(0, due - long) })
    }
    if (task.due === undefined || task.due >= DAYS) return now
    const [start, due] = pull(starts(task), task.due, by, DAYS, end).map(Math.round)
    return edit(now, id, { start, due })
  }
  const preview = drag ? drop(board, drag) : board
  const { at, heads, tall } = layout(view, preview, shown, width, folded, sort, board)
  const target = drag && laneOf(preview, drag.id)
  const pulled = drag && view === 'Timeline' ? preview.tasks[drag.id] : null
  const slot = drag && at.get(drag.id)
  const tag = pulled && slot && (pulled.due ?? DAYS) < DAYS && {
    x: slot[0],
    y: slot[1],
    width: slot[2],
    room: width,
    dates: [starts(pulled), pulled.due!] as [number, number],
    end: drag!.end,
  }

  const down = (e: PointerEvent<HTMLElement>, id: string) => {
    if (e.button || e.pointerType === 'touch') return
    // A quick pull leaves a small card at once. Held by what was pressed, a click still lands there.
    ;(e.target as Element).setPointerCapture(e.pointerId)
    press.current = { id, x: e.clientX, y: e.clientY, at: at.get(id)!, lastX: e.clientX, moved: false, end: endOf(e) }
  }
  const drags = (e: PointerEvent<HTMLElement>) => {
    if (!e.buttons) press.current = null
    const now = press.current
    if (!now || view === 'List' || view === 'Table') return
    const [dx, dy] = [(e.clientX - now.x) / zoom, (e.clientY - now.y) / zoom]
    if (!now.moved) {
      if (Math.hypot(dx, dy) < 5) return
      now.moved = true
      held.current = now.id
      e.currentTarget.setPointerCapture(e.pointerId)
    }
    // It leans the way it is pulled, and comes level when it is held still.
    const tilt = Math.max(-5, Math.min(5, (e.clientX - now.lastX) * 0.45))
    now.lastX = e.clientX
    clearTimeout(level.current)
    level.current = window.setTimeout(() => setDrag((last) => last && { ...last, tilt: 0 }), 70)
    setDrag({ id: now.id, x: now.at[0] + dx, y: now.at[1] + dy, from: now.at, tilt: view === 'Board' ? tilt : 0, by: dx / (width / DAYS), end: now.end })
  }
  const up = (save: boolean) => {
    clearTimeout(level.current)
    held.current = null
    if (drag && save) change((now) => (now.tasks[drag.id] && laneOf(now, drag.id) ? yours(drop(now, drag), drag.id) : now))
    setDrag(null)
  }

  const filters = ['Held by an agent', 'Late or today', 'High priority', null, ...project.modules.map(([name]) => name)]
  const column = width / 7
  const tick = width / DAYS
  return (
    <>
      <div className="lb-tabs">
        <div
          ref={tabs}
          className="pill-tabs"
          role="tablist"
          aria-label="Views of the tasks"
          onKeyDown={(e) => {
            const step = e.key === 'ArrowRight' ? 1 : e.key === 'ArrowLeft' ? -1 : 0
            if (!step) return
            const to = VIEWS[(VIEWS.findIndex(([name]) => name === view) + step + VIEWS.length) % VIEWS.length][0]
            setView(to)
            ;(e.currentTarget.querySelector(`[data-view="${to}"]`) as HTMLElement).focus()
          }}
        >
          {VIEWS.map(([name, Icon]) => (
            <button key={name} type="button" role="tab" data-view={name} aria-selected={view === name} tabIndex={view === name ? 0 : -1} onClick={() => setView(name)}>
              <Icon size={15} /> <span>{name}</span>
            </button>
          ))}
        </div>
        {filter && (
          <button type="button" className="lb-chip" onClick={() => setFilter('')} aria-label={`Clear the filter ${filter}`}>
            {filter} <X size={12} />
          </button>
        )}
        <Pick
          className="lb-push"
          items={filters.map((name) => name === null ? null : { name, on: filter === name, run: () => setFilter(filter === name ? '' : name) })}
        >
          <ListFilter size={15} /> <span>Filter</span>
        </Pick>
        <Pick
          items={FACTS.map((name) => ({
            name,
            stay: true,
            on: !off.includes(name),
            run: () => setOff(off.includes(name) ? off.filter((other) => other !== name) : [...off, name]),
          }))}
        >
          <SlidersHorizontal size={15} /> <span>Display</span>
        </Pick>
      </div>
      <div className="lb-scroll">
        <div className="lb-lanes" data-view={view} data-off={off.join(' ')} data-dragging={!!drag || undefined} style={{ width, height: tall }}>
          {view === 'Board' &&
            heads.map(({ status, x, count }) =>
              folded.includes(status) ? (
                <button key={status} type="button" className="lb-folded" style={{ translate: `${x}px 0` }} aria-label={`Open ${NAMES[status]}`} onClick={() => fold(status)}>
                  <Ring status={status} size={15} /> <span>{count}</span> <b>{NAMES[status]}</b>
                </button>
              ) : (
                <div key={status} className="lb-lane" data-over={target === status || undefined} style={{ translate: `${x}px 0` }}>
                  <Ring status={status} size={15} /> {NAMES[status]} <span>{count}</span>
                  <Pick
                    label={`More for ${NAMES[status]}`}
                    items={[
                      { name: 'New task here', icon: <Plus size={14} />, run: () => compose(status) },
                      { name: 'Fold', icon: <Minimize2 size={14} />, run: () => fold(status) },
                      { name: 'Show as a list', icon: <List size={14} />, run: () => setView('List') },
                    ]}
                  >
                    <Ellipsis size={15} />
                  </Pick>
                  <button type="button" aria-label={`Fold ${NAMES[status]}`} title="Fold" onClick={() => fold(status)}>
                    <Minimize2 size={13} />
                  </button>
                  <button type="button" aria-label={`New task in ${NAMES[status]}`} title="New task" onClick={() => compose(status)}>
                    <Plus size={15} />
                  </button>
                </div>
              ),
            )}
          {view === 'List' &&
            heads.map(({ status, y, count }) => (
              <div key={status} className="lb-band" style={{ translate: `0 ${y}px` }}>
                <Ring status={status} size={15} /> {NAMES[status]} <span>{count}</span>
                <button type="button" aria-label={`New task in ${NAMES[status]}`} title="New task" onClick={() => compose(status)}>
                  <Plus size={15} />
                </button>
              </div>
            ))}
          {view === 'Table' && (
            <div className="lb-band lb-columns">
              {COLUMNS.map((name) => (
                <button
                  key={name}
                  type="button"
                  data-sorted={sort?.by === name ? (sort.down ? 'down' : 'up') : undefined}
                  onClick={() => setSort(sort?.by !== name ? { by: name, down: false } : sort.down ? null : { by: name, down: true })}
                >
                  {name}
                </button>
              ))}
            </div>
          )}
          {view === 'Calendar' && (
            <>
              {['Mon', 'Tue', 'Wed', 'Thu', 'Fri', 'Sat', 'Sun'].map((name, i) => (
                <span key={name} className="lb-weekday" style={{ left: i * column + 8 }}>
                  {name}
                </span>
              ))}
              {Array.from({ length: DAYS }, (_, n) => (
                <i key={n} className="lb-day" data-today={n === TODAY || undefined} style={{ left: (n % 7) * column, top: 28 + Math.floor(n / 7) * WEEK, width: column, height: WEEK }}>
                  {n % 7 === 0 || n === 11 ? day(n) : day(n).split(' ')[1]}
                </i>
              ))}
              <span className="lb-weekday" style={{ left: 8, top: 28 + 3 * WEEK + 6 }}>
                No date
              </span>
            </>
          )}
          {view === 'Timeline' && (
            <>
              {Array.from({ length: DAYS }, (_, n) => (
                <i key={n} className="lb-day lb-tick" data-weekend={n % 7 > 4 || undefined} style={{ left: n * tick, top: 0, width: tick, height: tall }}>
                  {n % 7 === 0 ? day(n) : day(n).split(' ')[1]}
                </i>
              ))}
              <u className="lb-now" style={{ left: (TODAY + 0.5) * tick, height: tall - 30 }} />
              <span className="lb-weekday" style={{ left: 8, top: tall - 64 }}>
                No date
              </span>
            </>
          )}
          {drag && at.has(drag.id) && <SlotAt place={at.get(drag.id)!} />}
          {[...at.keys()].sort().map((id) => {
            const task = board.tasks[id]
            const lane = laneOf(preview, id)!
            const holder = board.holder[id]
            const by = board.by[id]
            const mine = drag?.id === id ? drag : null
            let [x, y, w, h] = at.get(id)!
            const barred = view === 'Timeline' && (task.due ?? DAYS) < DAYS
            if (mine && barred) [x, y, w] = bar(...pull(starts(task), task.due!, mine.by, DAYS, mine.end), tick, y)
            else if (mine) [x, y, w, h] = [mine.x, mine.y, mine.from[2], mine.from[3]]
            const due = <em className={tone(task, lane === 'done')}>{dueText(task)}</em>
            const label = task.label && (
              <>
                <i style={{ background: task.label[1] }} /> {task.label[0]}
              </>
            )
            return (
              <div
                key={id + (board.round[id] ?? 0)}
                className={`lb-card${lane === 'done' ? ' lb-done' : ''}${board.lifted === id ? ' lb-lifted' : ''}${mine ? ' lb-held' : ''}`}
                data-task={id}
                data-late={late(task) || undefined}
                style={{
                  translate: `${x}px ${y}px`,
                  rotate: mine ? `${mine.tilt}deg` : undefined,
                  width: w,
                  height: h,
                }}
              >
                <button
                  type="button"
                  className="lb-open"
                  aria-label={`${id}, ${task.title}, ${NAMES[lane]}`}
                  onPointerDown={(e) => down(e, id)}
                  onPointerMove={drags}
                  onPointerUp={() => up(true)}
                  onPointerCancel={() => up(false)}
                  onKeyDown={(e) => {
                    if (e.key === 'Escape' && drag) (e.stopPropagation(), up(false))
                  }}
                  onClick={() => {
                    const dragged = press.current?.moved
                    press.current = null
                    if (!dragged) open(id)
                  }}
                >
                  {barred && <Ends />}
                </button>
                {view === 'Board' ? (
                  <div className="lb-in" key="Board">
                    <div className="lb-id">
                      {id}
                      {task.bug && <Bug size={12} color="#F2665C" />}
                      {lane === 'done' ? <RingButton desk={desk} id={id} size={14} /> : <Bars level={task.level} />}
                    </div>
                    <div className="lb-title" style={{ WebkitLineClamp: lines(task) }}>
                      {task.title}
                    </div>
                    {holder ? (
                      <div className="lb-agent">
                        <u /> <AgentIcon name={holder} /> {holder} is working <span>{steps(board, id).join(' of ')}</span>
                      </div>
                    ) : by ? (
                      <div className="lb-agent lb-waits">
                        <AgentIcon name={by} /> {by} finished it
                        <button type="button" onClick={() => change((now) => yours(move(now, 'you', id, 'done'), id))}>
                          Approve
                        </button>
                      </div>
                    ) : (
                      <div className="lb-meta">
                        {label && <span className="lb-label">{label}</span>}
                        <span className="lb-module">{task.module}</span>
                        {due}
                      </div>
                    )}
                  </div>
                ) : view === 'List' || view === 'Table' ? (
                  <div className="lb-in lb-cells" key="row">
                    <RingButton desk={desk} id={id} />
                    <small>{id}</small>
                    <b>{task.title}</b>
                    {holder && (
                      <span className="lb-works">
                        <AgentIcon name={holder} size={13} /> {view === 'List' ? `${holder} is working` : holder}
                      </span>
                    )}
                    <span className="lb-status">
                      <Ring status={lane} size={13} /> {NAMES[lane]}
                    </span>
                    <span className="lb-pri">
                      <Bars level={task.level} /> <i>{PRIORITY[task.level]}</i>
                    </span>
                    <span className="lb-label">{label}</span>
                    <span className="lb-module">{task.module}</span>
                    {due}
                  </div>
                ) : (
                  <div className="lb-in lb-chipped" key="chip">
                    {holder ? <AgentIcon name={holder} size={13} /> : <RingButton desk={desk} id={id} size={13} />}
                    <b>{task.title}</b>
                  </div>
                )}
              </div>
            )
          })}
          {tag && <BarTag {...tag} />}
        </div>
      </div>
    </>
  )
}

// Where the card will land: one outline that glides from place to place.
const SlotAt = ({ place: [x, y, width, height] }: { place: Place }) => (
  <span className="lb-slot" style={{ translate: `${x}px ${y}px`, width, height }} />
)
