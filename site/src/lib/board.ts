import type { Agent } from '../components/AgentIcon'
import type { Status } from '../components/bits'
import type { NewTask, Project } from './projects'

// The hero's board as plain data. The agents and the person at the page change it
// through the same functions, so every page of the window shows the same thing.

export type Actor = Agent | 'you'
export type Task = {
  id: string
  title: string
  label?: [string, string]
  module: string
  // Days count from Monday 21 December.
  due?: number
  // Set once someone moves its bar on the Timeline; until then the bar's length is made up.
  start?: number
  level: number
  bug?: boolean
  note: string
  steps: string[]
  // Added by the demo: gone once it leaves Done, so it can be added again.
  demo?: true
}
export type Entry = { who: Actor; id: string; did: string; at: number }
export type Board = {
  tasks: Record<string, Task>
  lanes: Record<Status, string[]>
  archived: string[]
  // The steps of a task that are done.
  ticked: Record<string, number[]>
  holder: Record<string, Agent | undefined>
  // Who finished the task that waits in Review.
  by: Record<string, Agent | undefined>
  follow: Record<Actor, string | null>
  // A card that came back to To Do is drawn as a new one.
  round: Record<string, number>
  // The card an agent has in the air.
  lifted: string | null
  // What the person at the page moved or added: the demo never takes it out of Done.
  yours: Record<string, true>
  turn: number
  log: Entry[]
}

export const LANES: Status[] = ['todo', 'doing', 'review', 'done']
export const NAMES: Record<Status, string> = { todo: 'To Do', doing: 'In Progress', review: 'Review', done: 'Done' }
export const PRIORITY = ['None', 'Low', 'Medium', 'High']
export const AGENTS: Agent[] = ['claude', 'codex', 'gemini']
const ORDER: Actor[] = ['you', ...AGENTS]

export const TODAY = 7
export const day = (n: number) => (n < 11 ? `Dec ${21 + n}` : `Jan ${n - 10}`)
const WEEK = ['monday', 'tuesday', 'wednesday', 'thursday', 'friday', 'saturday', 'sunday']
// A bar on a timeline of some days, pulled by a number of them (part of one while it
// is in the hand): by one of its ends, which moves that date alone, or as a whole.
export type End = 'start' | 'due'
export function pull(start: number, due: number, by: number, days: number, end?: End): [number, number] {
  const within = (n: number, from: number, to: number) => Math.max(from, Math.min(to, n))
  if (end === 'start') return [within(start + by, 0, due), due]
  if (end === 'due') return [start, within(due + by, start, days - 1)]
  const all = within(by, -start, days - 1 - due)
  return [start + all, due + all]
}

export function dayOf(text: string): number | undefined {
  const word = text.trim().toLowerCase()
  if (word === 'today') return TODAY
  if (word === 'tomorrow') return TODAY + 1
  if (WEEK.includes(word)) return TODAY + (WEEK.indexOf(word) || 7)
  const [, month, n] = /^(dec|jan) (\d{1,2})$/.exec(word) ?? []
  if (!month || +n < 1 || +n > 31) return undefined
  return month === 'jan' ? +n + 10 : +n >= 21 ? +n - 21 : undefined
}

export const PLAN = ['Read the task', 'Make the change', 'Check it']
export const fromNew = (task: NewTask): Task => ({
  id: task.id,
  title: task.title,
  module: task.module,
  level: task.level,
  due: dayOf(task.day),
  note: '',
  steps: PLAN,
  demo: true,
})

export function start(project: Project, now = Date.now()): Board {
  const tasks = Object.fromEntries(
    project.cards.map(({ id, title, label, module, due, level, bug }) => {
      const [note, ...steps] = project.notes[id]
      return [id, { id, title, label, module, level, bug, note, steps, due: due === undefined ? undefined : dayOf(due) }]
    }),
  )
  const ids = project.cards.map((card) => card.id)
  const [claude, codex, gemini, waits] = ids.slice(4)
  const minutes = (n: number) => now - n * 60_000
  return {
    tasks,
    lanes: { todo: ids.slice(0, 4), doing: [claude, codex, gemini], review: [waits], done: [] },
    archived: [],
    ticked: { [claude]: [0], [codex]: [0], [waits]: [0, 1, 2] },
    holder: { [claude]: 'claude', [codex]: 'codex', [gemini]: 'gemini' },
    by: { [waits]: 'claude' },
    follow: { claude, codex, gemini, you: null },
    round: {},
    lifted: null,
    yours: {},
    turn: 0,
    log: [
      { who: 'claude', id: waits, did: 'finished', at: minutes(4) },
      { who: 'claude', id: claude, did: 'claimed', at: minutes(4) },
      { who: 'gemini', id: gemini, did: 'claimed', at: minutes(9) },
      { who: 'codex', id: codex, did: 'claimed', at: minutes(16) },
      { who: 'you', id: ids[0], did: 'added', at: minutes(52) },
    ],
  }
}

export const laneOf = (board: Board, id: string) => LANES.find((lane) => board.lanes[lane].includes(id))
const say = (board: Board, who: Actor, id: string, did: string): Board => ({
  ...board,
  log: [{ who, id, did, at: Date.now() }, ...board.log].slice(0, 60),
})
const without = (board: Board, id: string) =>
  Object.fromEntries(LANES.map((lane) => [lane, board.lanes[lane].filter((other) => other !== id)])) as Board['lanes']

export type Step = { actor: Actor; id: string; to: Status; add?: NewTask }
// What happens next: an agent hands in what it holds or claims the top of To Do,
// and with nobody at the page the demo's user approves what waits. Each takes its
// turn. With nothing left to claim, an agent adds what it found.
export function next(board: Board, alone: boolean, adds: NewTask[], leave?: string | null): Step | null {
  const free = (id: string) => id !== leave
  for (let i = 0; i < ORDER.length; i++) {
    const actor = ORDER[(board.turn + i) % ORDER.length]
    if (actor === 'you') {
      const id = board.lanes.review.find(free)
      if (alone && id) return { actor, id, to: 'done' }
      continue
    }
    const held = board.lanes.doing.find((id) => board.holder[id] === actor && free(id))
    if (held) return { actor, id: held, to: 'review' }
    const top = board.lanes.todo.find(free)
    if (top) return { actor, id: top, to: 'doing' }
  }
  const add = adds.find((task) => !board.tasks[task.id])
  return add ? { actor: AGENTS[board.turn % 3], id: add.id, to: 'todo', add } : null
}

const DID: Record<Status, string> = { todo: 'moved to To Do', doing: 'moved to In Progress', review: 'moved to Review', done: 'moved to Done' }

// Moves a task to a lane, `index` places down, or where that lane takes new ones.
export function move(board: Board, actor: Actor, id: string, to: Status, index?: number): Board {
  const agent = actor === 'you' ? undefined : actor
  const lanes = without(board, id)
  lanes[to].splice(index ?? (to === 'done' ? 0 : lanes[to].length), 0, id)
  const all = board.tasks[id].steps.map((_, i) => i)
  const from = laneOf(board, id)
  const same = from === to
  const did =
    agent && to === 'doing' ? 'claimed' : agent && to === 'review' ? 'finished' : from === 'review' && to === 'done' ? 'approved' : DID[to]
  const moved: Board = {
    ...board,
    lanes,
    holder: { ...board.holder, [id]: same ? board.holder[id] : to === 'doing' ? agent : undefined },
    by: { ...board.by, [id]: same ? board.by[id] : to === 'review' ? agent : undefined },
    ticked: to === 'review' && agent ? { ...board.ticked, [id]: all } : board.ticked,
    // Nobody points at a task the person took.
    follow: agent || same ? board.follow : drop(board.follow, id),
  }
  return same ? moved : say(moved, actor, id, did)
}
const drop = (follow: Board['follow'], id: string) =>
  Object.fromEntries(Object.entries(follow).map(([who, at]) => [who, at === id ? null : at])) as Board['follow']

// The demo's own move. Every agent at work ticks a step, and Done lets go of its
// oldest: it starts again in To Do, so the board never runs dry.
export function play(board: Board, { actor, id, to, add: task }: Step): Board {
  if (task) return { ...add(board, actor, fromNew(task)), turn: board.turn + 1 }
  let after: Board = { ...move(board, actor, id, to), lifted: id, turn: board.turn + 1 }
  for (const other of after.lanes.doing) {
    const at = after.tasks[other].steps.findIndex((_, i) => !after.ticked[other]?.includes(i))
    if (other !== id && after.holder[other] && at >= 0) after = { ...after, ticked: { ...after.ticked, [other]: [...(after.ticked[other] ?? []), at] } }
  }
  const old = after.lanes.done.length > 3 && actor === 'you' ? after.lanes.done.findLast((other) => !after.yours[other]) : undefined
  if (!old) return after
  const lanes = without(after, old)
  if (after.tasks[old].demo) {
    const { [old]: _, ...tasks } = after.tasks
    return { ...after, tasks, lanes, follow: drop(after.follow, old), log: after.log.filter((entry) => entry.id !== old) }
  }
  lanes.todo.push(old)
  return {
    ...after,
    lanes,
    round: { ...after.round, [old]: (after.round[old] ?? 0) + 1 },
    ticked: { ...after.ticked, [old]: [] },
    follow: drop(after.follow, old),
  }
}

export const yours = (board: Board, id: string): Board => ({ ...board, lifted: null, yours: { ...board.yours, [id]: true } })

export function add(board: Board, actor: Actor, task: Task, lane: Status = 'todo'): Board {
  const lanes = { ...board.lanes, [lane]: lane === 'done' ? [task.id, ...board.lanes.done] : [...board.lanes[lane], task.id] }
  return say({ ...board, tasks: { ...board.tasks, [task.id]: task }, lanes }, actor, task.id, 'added')
}
export function nextId(board: Board, project: Project) {
  const key = project.cards[0].id.split('-')[0]
  const used = [...Object.keys(board.tasks), ...project.adds.map((task) => task.id)].map((id) => +id.split('-')[1])
  return `${key}-${Math.max(...used) + 1}`
}
export const edit = (board: Board, id: string, change: Partial<Task>): Board => ({
  ...board,
  tasks: { ...board.tasks, [id]: { ...board.tasks[id], ...change } },
})
export function tick(board: Board, id: string, step: number): Board {
  const now = board.ticked[id] ?? []
  return { ...board, ticked: { ...board.ticked, [id]: now.includes(step) ? now.filter((i) => i !== step) : [...now, step] } }
}
// An agent takes a task now, whatever else it holds.
export const hand = (board: Board, agent: Agent, id: string): Board => {
  const moved = laneOf(board, id) === 'doing' ? say({ ...board, holder: { ...board.holder, [id]: agent } }, agent, id, 'claimed') : move(board, agent, id, 'doing')
  return { ...moved, follow: { ...drop(moved.follow, id), [agent]: id } }
}
export const takeBack = (board: Board, id: string): Board =>
  say({ ...board, holder: { ...board.holder, [id]: undefined }, follow: drop(board.follow, id) }, 'you', id, 'took back')
// Not good enough: whoever finished it goes on, from the last step.
export function sendBack(board: Board, id: string): Board {
  const agent = board.by[id]
  const back = move(board, 'you', id, 'doing')
  return {
    ...back,
    holder: { ...back.holder, [id]: agent },
    follow: agent ? { ...back.follow, [agent]: id } : back.follow,
    ticked: { ...back.ticked, [id]: (back.ticked[id] ?? []).slice(0, -1) },
    log: [{ ...back.log[0], did: 'sent back' }, ...back.log.slice(1)],
  }
}
export const archive = (board: Board, id: string): Board =>
  say(
    { ...board, lanes: without(board, id), archived: [id, ...board.archived], holder: { ...board.holder, [id]: undefined }, follow: drop(board.follow, id) },
    'you',
    id,
    'archived',
  )
export const restore = (board: Board, id: string): Board =>
  say({ ...board, archived: board.archived.filter((other) => other !== id), lanes: { ...board.lanes, todo: [id, ...board.lanes.todo] } }, 'you', id, 'restored')

export type Read = { parts: { text: string; fact?: boolean }[]; title: string; module?: string; level?: number; due?: number }
// Reads the facts in a title: #Module, !priority, and a day at its end. The first
// of a kind counts, and another one stays as text.
export function read(text: string, modules: string[]): Read {
  const names = [...modules].sort((a, b) => b.length - a.length).map((name) => name.replace(/[.*+?^${}()|[\]\\]/g, '\\$&'))
  const facts = new RegExp(
    `(?<=^|\\s)(?:#(${names.join('|')})|!(low|medium|high)|(today|tomorrow|${WEEK.join('|')}|(?:dec|jan) \\d{1,2})(?=\\s*(?:$|[#!])))(?=\\s|$)`,
    'gi',
  )
  const found: Read = { parts: [], title: '' }
  let from = 0
  for (const match of text.matchAll(facts)) {
    const [whole, module, level, date] = match
    const due = date ? dayOf(date) : undefined
    if (module && !found.module) found.module = modules.find((name) => name.toLowerCase() === module.toLowerCase())
    else if (level && found.level === undefined) found.level = PRIORITY.findIndex((name) => name.toLowerCase() === level.toLowerCase())
    else if (due !== undefined && found.due === undefined) found.due = due
    else continue
    if (match.index > from) found.parts.push({ text: text.slice(from, match.index) })
    found.parts.push({ text: whole, fact: true })
    from = match.index + whole.length
  }
  if (from < text.length) found.parts.push({ text: text.slice(from) })
  found.title = found.parts.filter((part) => !part.fact).map((part) => part.text).join(' ').replace(/\s+/g, ' ').trim()
  return found
}
