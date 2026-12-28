import { useEffect, useRef, useState, type PointerEvent } from 'react'
import { ArchiveRestore, Archive as Box, Check, Copy, Diamond, Plus, RotateCcw, Send, Square, Trash2, X } from 'lucide-react'
import { AGENTS, archive, day, edit, hand, laneOf, LANES, move, NAMES, PRIORITY, restore, sendBack, takeBack, tick, TODAY, yours, type Board, type Entry } from '@/lib/board'
import { PROJECTS, type Colors, type Project } from '@/lib/projects'
import { AgentIcon } from './AgentIcon'
import { Bars, copy, REDUCED, Ring } from './bits'
import { dueText, late, Line, Pick, steps, tone, useKeyboard, type Desk } from './BoardParts'

const ago = (at: number) => {
  const minutes = Math.floor((Date.now() - at) / 60_000)
  return minutes < 1 ? 'now' : `${minutes} min`
}
const urgent = (board: Board) => (a: string, b: string) =>
  board.tasks[b].level - board.tasks[a].level || (board.tasks[a].due ?? 99) - (board.tasks[b].due ?? 99)
const some = (n: number, one: string, many = `${one}s`) => `${n} ${n === 1 ? one : many}`

function Changes({ desk: { board, open }, only, most }: { desk: Desk; only?: string; most: number }) {
  const entries = board.log.filter((entry) => board.tasks[entry.id] && (!only || entry.id === only)).slice(0, most)
  const who = ({ who }: Entry) => (who === 'you' ? 'You' : who)
  return (
    <div className="lb-log">
      {entries.map((entry) => (
        <button key={`${entry.at}${entry.id}${entry.did}`} type="button" disabled={!!only} onClick={() => open(entry.id)}>
          {entry.who === 'you' ? <i>Y</i> : <AgentIcon name={entry.who} size={14} />}
          <span>
            <b>{who(entry)}</b> {entry.did} {only ? 'it' : board.tasks[entry.id].title}
          </span>
          <em>{ago(entry.at)}</em>
        </button>
      ))}
    </div>
  )
}

const Bar = ({ part }: { part: number }) => (
  <u className="lb-bar">
    <b style={{ width: `${part * 100}%` }} />
  </u>
)

export function HomePage({ desk }: { desk: Desk }) {
  const { board, change, open } = desk
  const { todo, doing, review } = board.lanes
  const due = [...todo, ...doing].filter((id) => (board.tasks[id].due ?? 99) <= TODAY)
  const working = doing.filter((id) => board.holder[id]).length
  const upNext = todo.filter((id) => !due.includes(id)).sort(urgent(board)).slice(0, 3)
  const hour = new Date().getHours()
  return (
    <div className="lb-pad">
      <h4>Good {hour < 12 ? 'morning' : hour < 18 ? 'afternoon' : 'evening'}</h4>
      <p>
        {some(review.length, 'task waits', 'tasks wait')} for you, and {some(working, 'agent is', 'agents are')} working.
      </p>
      <div className="lb-crew">
        {AGENTS.map((agent) => {
          const id = doing.find((held) => board.holder[held] === agent) ?? review.findLast((waits) => board.by[waits] === agent)
          const task = id && board.tasks[id]
          const waits = id && board.by[id]
          const [done, all] = id ? steps(board, id) : [0, 1]
          return (
            <div key={agent} data-task={id} data-agent={id ? agent : undefined}>
              <AgentIcon name={agent} size={16} />
              <span>
                <small>{waits ? `${agent} finished` : id ? `${agent} is working` : agent}</small>
                {task ? task.title : 'Free for the next task'}
              </span>
              {id && !waits && (
                <>
                  <em>
                    {done} of {all} steps
                  </em>
                  <Bar part={all ? done / all : 0} />
                </>
              )}
              {waits && (
                <button type="button" className="lb-do" onClick={() => change((now) => yours(move(now, 'you', id, 'done'), id))}>
                  Approve
                </button>
              )}
              {id && (
                <button type="button" className="lb-quiet" onClick={() => open(id)}>
                  Open
                </button>
              )}
            </div>
          )
        })}
      </div>
      <div className="lb-two">
        <section>
          <h5>
            Today <em>{due.length + review.length}</em>
          </h5>
          {due.map((id) => (
            <Line key={id} desk={desk} id={id} says={<em className={tone(board.tasks[id])}>{late(board.tasks[id]) ? `${TODAY - board.tasks[id].due!} days late` : 'Today'}</em>} />
          ))}
          {review.map((id) => (
            <Line key={id} desk={desk} id={id} says={<em>Waiting for you</em>} />
          ))}
          <h5>
            Up next <em>{upNext.length}</em>
          </h5>
          {upNext.map((id) => (
            <Line key={id} desk={desk} id={id} />
          ))}
          {!upNext.length && <p>Nothing is left in To Do.</p>}
        </section>
        <section>
          <h5>Since yesterday</h5>
          <Changes desk={desk} most={9} />
        </section>
      </div>
    </div>
  )
}

const inModule = (board: Board, name: string) => LANES.flatMap((lane) => board.lanes[lane]).filter((id) => board.tasks[id].module === name)
// How much of a module is done, with what was done before the tasks on the board.
export function progress(project: Project, board: Board, name: string) {
  const before = project.modules.find(([module]) => module === name)![1]
  const ids = inModule(board, name)
  const done = before + ids.filter((id) => laneOf(board, id) === 'done').length
  const all = before + ids.length
  return { done, all, part: all ? done / all : 0 }
}

export function OverviewPage({ desk }: { desk: Desk }) {
  const { project, board, go } = desk
  const total = LANES.reduce((n, lane) => n + board.lanes[lane].length, 0)
  const next = [...board.lanes.doing, ...[...board.lanes.todo].sort(urgent(board))].slice(0, 5)
  return (
    <div className="lb-pad">
      <h4>{project.name}</h4>
      <p>{project.brief}</p>
      <div className="lb-parts">
        {[...LANES].reverse().map((lane) => (
          <i key={lane} data-lane={lane} style={{ flexGrow: board.lanes[lane].length }} />
        ))}
      </div>
      <div className="lb-legend">
        {[...LANES].reverse().map((lane) => (
          <button key={lane} type="button" onClick={() => go('tasks')}>
            <Ring status={lane} size={13} /> {NAMES[lane]} <em>{board.lanes[lane].length}</em>
          </button>
        ))}
        <span>{some(total, 'task')}</span>
      </div>
      <div className="lb-two">
        <section>
          <h5>Next</h5>
          {next.map((id) => (
            <Line key={id} desk={desk} id={id} />
          ))}
          {!next.length && <p>Nothing is left to do.</p>}
        </section>
        <section>
          <h5>Modules</h5>
          {project.modules.map(([name]) => {
            const { done, all, part } = progress(project, board, name)
            return (
              <button key={name} type="button" className="lb-progress" onClick={() => go('tasks', name)}>
                <span>{name}</span>
                <em>
                  {done} of {all}
                </em>
                <Bar part={part} />
              </button>
            )
          })}
          <h5>Last changes</h5>
          <Changes desk={desk} most={4} />
        </section>
      </div>
    </div>
  )
}

export function ModulesPage({ desk }: { desk: Desk }) {
  const { project, board, go, compose } = desk
  return (
    <div className="lb-pad">
      <h4>Modules</h4>
      <p>The parts of {project.name}, each with what is left to do.</p>
      <div className="lb-modules">
        {project.modules.map(([name]) => {
          const { done, all, part } = progress(project, board, name)
          const open = inModule(board, name).filter((id) => laneOf(board, id) !== 'done')
          return (
            <section key={name}>
              <button type="button" className="lb-progress" onClick={() => go('tasks', name)}>
                <span>{name}</span>
                <em>
                  {done} of {all}
                </em>
                <Bar part={part} />
              </button>
              {open.slice(0, 6).map((id) => (
                <Line key={id} desk={desk} id={id} />
              ))}
              {!open.length && <p>Everything here is done.</p>}
              <button type="button" className="lb-more" onClick={() => compose('todo', name)}>
                <Plus size={14} /> New task
              </button>
            </section>
          )
        })}
      </div>
    </div>
  )
}

type Node = { text: string; x: number; y: number; choice?: boolean; agent?: boolean }
export type Sketch = { nodes: Node[]; edges: [number, number, string?][]; left: number }
export const sketch = ({ flow }: Project): Sketch => {
  const first = REDUCED ? flow.nodes.length : 3
  const nodes = flow.nodes.slice(0, first).map(([text, x, y, choice]) => ({ text, x, y, choice }))
  return { nodes, edges: flow.edges.filter(([a, b]) => a < first && b < first), left: flow.nodes.length - first }
}
const size = ({ choice }: Node) => (choice ? [150, 78] : [142, 46])

// The project's diagram: claude draws the rest of it while someone looks, and
// every step can be dragged, renamed, joined to a new one, and deleted.
export function DesignPage({ desk, seen, zoom, draw, setDraw }: { desk: Desk; seen: boolean; zoom: number; draw: Sketch; setDraw: (to: (draw: Sketch) => Sketch) => void }) {
  const { flow } = desk.project
  const [chosen, setChosen] = useState<number | null>(null)
  const grip = useRef<[number, number] | null>(null)
  const { nodes, edges, left } = draw
  const drawn = nodes.findLastIndex((node) => node.agent)

  useEffect(() => {
    if (!seen || !left) return
    const timer = setTimeout(
      () =>
        setDraw((now) => {
          const i = flow.nodes.length - now.left
          const [text, x, y, choice] = flow.nodes[i]
          // The person may have added steps meanwhile: claude's go by their text.
          const at = (n: number) => (n === i ? now.nodes.length : now.nodes.findIndex((node) => node.text === flow.nodes[n][0]))
          const joins = flow.edges
            .filter(([a, b]) => Math.max(a, b) === i)
            .map(([a, b, label]): Sketch['edges'][number] => [at(a), at(b), label])
            .filter(([a, b]) => a >= 0 && b >= 0)
          return { nodes: [...now.nodes, { text, x, y, choice, agent: true }], edges: [...now.edges, ...joins], left: now.left - 1 }
        }),
      1700,
    )
    return () => clearTimeout(timer)
  }, [seen, left, flow, setDraw])

  const put = (i: number, change: Partial<Node>) => setDraw((now) => ({ ...now, nodes: now.nodes.map((node, n) => (n === i ? { ...node, ...change } : node)) }))
  const addNode = (choice: boolean) => {
    const from = chosen === null ? null : nodes[chosen]
    let [x, y] = from ? [Math.min(from.x + 220, 820), from.y] : [40, 40]
    while (nodes.some((node) => Math.abs(node.x - x) < 150 && Math.abs(node.y - y) < 60)) y = y > 440 ? 20 : y + 70
    setDraw((now) => ({ ...now, nodes: [...now.nodes, { text: choice ? 'A choice?' : 'New step', x, y, choice }], edges: chosen === null ? now.edges : [...now.edges, [chosen, now.nodes.length]] }))
    setChosen(nodes.length)
  }
  const remove = (i: number) => {
    const after = (n: number) => (n > i ? n - 1 : n)
    setDraw((now) => ({ ...now, nodes: now.nodes.filter((_, n) => n !== i), edges: now.edges.filter(([a, b]) => a !== i && b !== i).map(([a, b, label]) => [after(a), after(b), label]) }))
    setChosen(null)
  }
  const pull = (e: PointerEvent, i: number) => {
    if (!grip.current || !e.buttons) return
    const [x, y] = [e.clientX / zoom - grip.current[0], e.clientY / zoom - grip.current[1]]
    put(i, { x: Math.max(4, Math.min(850, x)), y: Math.max(4, Math.min(500, y)) })
  }
  return (
    <>
      <div className="lb-tabs">
        <b>{flow.name}</b>
        <small>{left ? 'claude is drawing' : some(nodes.length, 'step')}</small>
        {chosen !== null && nodes[chosen] && (
          <>
            <input key={chosen} aria-label="Text of the step" maxLength={18} value={nodes[chosen].text} onChange={(e) => put(chosen, { text: e.target.value })} />
            <button type="button" onClick={() => remove(chosen)}>
              <Trash2 size={14} /> <span>Delete</span>
            </button>
          </>
        )}
        <button type="button" className="lb-push" onClick={() => addNode(false)}>
          <Square size={14} /> <span>Step</span>
        </button>
        <button type="button" onClick={() => addNode(true)}>
          <Diamond size={14} /> <span>Choice</span>
        </button>
      </div>
      <div className="lb-scroll lb-flow" onPointerDown={(e) => e.target === e.currentTarget && setChosen(null)}>
        <svg aria-hidden>
          {edges.map(([a, b, label]) => {
            const [from, to] = [nodes[a], nodes[b]]
            const [[fw, fh], [tw, th]] = [size(from), size(to)]
            const [cx, cy] = [to.x + tw / 2 - from.x - fw / 2, to.y + th / 2 - from.y - fh / 2]
            // Out of the side that faces the next step, into the side that faces this one.
            const flat = Math.abs(cx) - (fw + tw) / 2 > Math.abs(cy) - (fh + th) / 2
            const s = Math.sign(flat ? cx : cy) || 1
            const p = flat ? [from.x + (s > 0 ? fw : 0), from.y + fh / 2] : [from.x + fw / 2, from.y + (s > 0 ? fh : 0)]
            const q = flat ? [to.x + (s > 0 ? 0 : tw) - 5 * s, to.y + th / 2] : [to.x + tw / 2, to.y + (s > 0 ? 0 : th) - 5 * s]
            const bend = Math.max(24, Math.abs(flat ? q[0] - p[0] : q[1] - p[1]) / 2) * s
            const [c, d] = flat ? [[p[0] + bend, p[1]], [q[0] - bend, q[1]]] : [[p[0], p[1] + bend], [q[0], q[1] - bend]]
            const head = flat ? `M${q[0] - 6 * s} ${q[1] - 4}l${7 * s} 4l${-7 * s} 4` : `M${q[0] - 4} ${q[1] - 6 * s}l4 ${7 * s}l4 ${-7 * s}`
            return (
              <g key={`${from.text}-${to.text}-${a}-${b}`}>
                <path pathLength="1" d={`M${p} C${c} ${d} ${q}`} />
                <path d={head} />
                {label && (
                  <text x={(p[0] + q[0]) / 2} y={(p[1] + q[1]) / 2 - 7}>
                    {label}
                  </text>
                )}
              </g>
            )
          })}
        </svg>
        {nodes.map((node, i) => {
          const [width, height] = size(node)
          return (
            <button
              key={i}
              type="button"
              className="lb-node"
              data-choice={node.choice || undefined}
              data-agent={i === drawn ? 'claude' : undefined}
              aria-pressed={chosen === i}
              style={{ translate: `${node.x}px ${node.y}px`, width, height }}
              onPointerDown={(e) => {
                e.currentTarget.setPointerCapture(e.pointerId)
                grip.current = [e.clientX / zoom - node.x, e.clientY / zoom - node.y]
                setChosen(i)
              }}
              onPointerMove={(e) => pull(e, i)}
              onPointerUp={() => (grip.current = null)}
              onFocus={() => setChosen(i)}
              onKeyDown={(e) => {
                const by = { ArrowLeft: [-10, 0], ArrowRight: [10, 0], ArrowUp: [0, -10], ArrowDown: [0, 10] }[e.key]
                if (by) (e.preventDefault(), put(i, { x: node.x + by[0], y: node.y + by[1] }))
                if (e.key === 'Delete') remove(i)
              }}
            >
              {node.choice && (
                <svg viewBox="0 0 150 78" aria-hidden>
                  <path d="M75 1l74 38-74 38L1 39z" />
                </svg>
              )}
              <span>{node.text}</span>
            </button>
          )
        })}
      </div>
    </>
  )
}

export const PACES = [
  ['Calm', 4200],
  ['Normal', 1500],
  ['Quick', 500],
] as const

export function SettingsPage({
  desk,
  colors,
  paint,
  pace,
  setPace,
  pointers,
  setPointers,
  reset,
}: {
  desk: Desk
  colors: Colors
  paint: (colors: Colors) => void
  pace: number
  setPace: (pace: number) => void
  pointers: boolean
  setPointers: (on: boolean) => void
  reset: () => void
}) {
  return (
    <div className="lb-pad lb-settings">
      <h4>Settings</h4>
      <p>For this window. The whole page follows the theme.</p>
      <div>
        <span>
          Theme <small>The colors of {desk.project.name}</small>
        </span>
        {PROJECTS.map((project) => (
          <button
            key={project.name}
            type="button"
            className="lb-swatch"
            aria-label={`The colors of ${project.name}`}
            aria-pressed={project.colors[0] === colors[0]}
            style={{ background: `linear-gradient(135deg, ${project.colors.slice(0, 3)})` }}
            onClick={() => paint(project.colors)}
          />
        ))}
      </div>
      <div>
        <span>
          Agents work <small>How long they take between two moves</small>
        </span>
        <div className="lb-choice" role="group" aria-label="How fast agents work">
          {PACES.map(([name, wait]) => (
            <button key={name} type="button" aria-pressed={pace === wait} onClick={() => setPace(wait)}>
              {name}
            </button>
          ))}
        </div>
      </div>
      <div>
        <span>
          Agent pointers <small>Show where each agent is</small>
        </span>
        <button type="button" role="switch" className="lb-toggle" aria-checked={pointers} aria-label="Agent pointers" onClick={() => setPointers(!pointers)} />
      </div>
      <div>
        <span>
          Start over <small>Every task goes back to where it was</small>
        </span>
        <button type="button" className="lb-quiet" onClick={reset}>
          <RotateCcw size={13} /> Start over
        </button>
      </div>
    </div>
  )
}

export function ArchivePage({ desk: { board, change } }: { desk: Desk }) {
  return (
    <div className="lb-pad lb-settings">
      <h4>Archive</h4>
      <p>{board.archived.length ? 'Archived tasks keep their notes and history.' : 'Nothing is archived. Open a task and archive it to see it here.'}</p>
      {board.archived.map((id) => (
        <div key={id}>
          <span>
            {board.tasks[id].title} <small>{id}</small>
          </span>
          <button type="button" className="lb-quiet" onClick={() => change((now) => restore(now, id))}>
            <ArchiveRestore size={13} /> Restore
          </button>
        </div>
      ))}
    </div>
  )
}

export function TaskPanel({ desk, id }: { desk: Desk; id: string }) {
  const { project, board, change, open } = desk
  const [copied, setCopied] = useState(false)
  const panel = useKeyboard<HTMLElement>()
  const task = board.tasks[id]
  const lane = laneOf(board, id)!
  const holder = board.holder[id]
  const by = board.by[id]
  const ticked = board.ticked[id] ?? []
  const now = holder ? task.steps.findIndex((_, i) => !ticked.includes(i)) : -1
  const set = (to: Partial<typeof task>) => change((all) => edit(all, id, to))
  const text = () => [`# ${id} ${task.title}`, task.note, ...task.steps.map((step, i) => `- [${ticked.includes(i) ? 'x' : ' '}] ${step}`)].filter(Boolean).join('\n')
  return (
    <aside ref={panel} tabIndex={-1} className="lb-panel" aria-label={`${id}, ${task.title}`}>
      <div className="lb-top">
        <small>{id}</small>
        <Pick
          className="lb-do"
          items={[
            { name: copied ? 'Copied' : 'Copy for any agent', icon: <Copy size={14} />, run: () => copy(text()).then(() => setCopied(true)) },
            null,
            ...AGENTS.map((agent) => ({
              name: `Give it to ${agent}`,
              icon: <AgentIcon name={agent} />,
              on: holder === agent,
              run: () => change((all) => yours(hand(all, agent, id), id)),
            })),
          ]}
        >
          <Send size={13} /> Hand off
        </Pick>
        <button type="button" aria-label="Archive" title="Archive" onClick={() => (open(null), change((all) => archive(all, id)))}>
          <Box size={15} />
        </button>
        <button type="button" aria-label="Close the task" title="Close" onClick={() => open(null)}>
          <X size={16} />
        </button>
      </div>
      <div className="lb-body">
        <textarea
          aria-label="Title"
          rows={task.title.length > 34 ? 2 : 1}
          value={task.title}
          onChange={(e) => set({ title: e.target.value.replace(/\n/g, ' ') })}
          onBlur={() => !task.title.trim() && set({ title: 'Untitled' })}
          onKeyDown={(e) => e.key === 'Enter' && (e.preventDefault(), e.currentTarget.blur())}
        />
        <div className="lb-facts">
          <Pick
            label="Status"
            items={LANES.map((to) => ({ name: NAMES[to], icon: <Ring status={to} />, on: to === lane, run: () => to !== lane && change((all) => yours(move(all, 'you', id, to), id)) }))}
          >
            <Ring status={lane} /> {NAMES[lane]}
          </Pick>
          <Pick label="Priority" items={[3, 2, 1, 0].map((level) => ({ name: PRIORITY[level], icon: <Bars level={level} />, on: level === task.level, run: () => set({ level }) }))}>
            <Bars level={task.level} /> {PRIORITY[task.level]}
          </Pick>
          <Pick
            label="Due date"
            items={[
              ...[TODAY, TODAY + 1, TODAY + 3, TODAY + 7].map((due, i) => ({ name: ['Today', 'Tomorrow', 'Thursday', 'Next Monday'][i], on: due === task.due, run: () => set({ due }) })),
              null,
              { name: 'No date', on: task.due === undefined, run: () => set({ due: undefined }) },
            ]}
          >
            <span className={tone(task, lane === 'done')}>{dueText(task) || 'No date'}</span>
          </Pick>
          <Pick label="Module" items={project.modules.map(([module]) => ({ name: module, on: module === task.module, run: () => set({ module }) }))}>
            {task.module}
          </Pick>
        </div>
        {holder && (
          <div className="lb-turn">
            <AgentIcon name={holder} size={15} /> {holder} is working
            <button type="button" onClick={() => change((all) => yours(takeBack(all, id), id))}>
              Take back
            </button>
          </div>
        )}
        {by && (
          <div className="lb-turn">
            <AgentIcon name={by} size={15} /> {by} finished it
            <button type="button" onClick={() => change((all) => yours(sendBack(all, id), id))}>
              Send back
            </button>
            <button type="button" className="lb-do" onClick={() => change((all) => yours(move(all, 'you', id, 'done'), id))}>
              Approve
            </button>
          </div>
        )}
        {task.note && <p>{task.note}</p>}
        <ul>
          {task.steps.map((step, i) => (
            <li key={i} data-agent={i === now ? holder : undefined} data-now={i === now || undefined}>
              <button type="button" role="checkbox" aria-checked={ticked.includes(i)} onClick={() => change((all) => tick(all, id, i))}>
                <i>{ticked.includes(i) && <Check size={11} strokeWidth={3} />}</i> {step}
              </button>
            </li>
          ))}
        </ul>
        <h5>History</h5>
        <Changes desk={desk} only={id} most={8} />
        {task.due !== undefined && lane !== 'done' && late(task) && <p className="lb-late">It was due {day(task.due)}.</p>}
      </div>
    </aside>
  )
}
