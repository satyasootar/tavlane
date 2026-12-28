import { useEffect, useRef, useState } from 'react'
import { Calendar, CornerDownLeft, Layers, Plus, X } from 'lucide-react'
import { add, day, dayOf, fromNew, NAMES, LANES, nextId, PLAN, PRIORITY, read, TODAY, yours } from '@/lib/board'
import { Bars, REDUCED, Ring, useInView, type Status } from './bits'
import { Pick, type Desk } from './BoardParts'

type Facts = { lane?: Status; module?: string; level?: number; due?: number }

// New task, over the corner of the board. Until someone uses it, it writes tasks by
// itself: a title, whose #, ! and day set the facts under it, then the next one.
// Then it is a real field, and what is written lands on the board, where agents take it.
export function Composer({ desk, demo, first, use, close }: { desk: Desk; demo: boolean; first: Facts; use: () => void; close: () => void }) {
  const { project, board, change } = desk
  const [box, seen] = useInView<HTMLDivElement>(0.4)
  const field = useRef<HTMLTextAreaElement>(null)
  const [written, setWritten] = useState('')
  const [facts, setFacts] = useState(first)
  const [says, setSays] = useState('')
  const [turn, setTurn] = useState(0)
  // Letters typed; then the button is pressed (all + 1), and the task is added (all + 2).
  const [step, setStep] = useState(0)

  const task = project.adds[turn % project.adds.length]
  const line = `${task.title} #${task.module} !${task.priority.toLowerCase()} ${task.day.toLowerCase()}`
  const all = line.length
  const still = REDUCED ? all : step
  const added = demo && still === all + 2

  useEffect(() => {
    if (!demo || !seen || REDUCED) return
    // It waits while the task it would write is still on the board.
    const wait = step < all ? (step === 0 ? 700 : 62) : [2200, 200, 1700][step - all]
    const timer = setTimeout(() => {
      if (step === 0 && board.tasks[task.id]) return setTurn(turn + 1)
      if (step === all + 1) change((now) => (now.tasks[task.id] ? now : add(now, 'you', fromNew(task))))
      if (added) setTurn(turn + 1)
      setStep(added ? 0 : step + 1)
    }, wait)
    return () => clearTimeout(timer)
  }, [demo, seen, step, all, added, turn, task, board.tasks, change])

  useEffect(() => {
    if (!demo) field.current!.focus({ preventScroll: true })
  }, [demo])

  const names = project.modules.map(([name]) => name)
  const text = demo ? (added ? '' : line.slice(0, still)) : written
  const got = read(text, names)
  const lane = facts.lane ?? 'todo'
  const level = facts.level ?? got.level
  const module = facts.module ?? got.module
  const due = facts.due ?? got.due
  const set = (to: Facts) => (setFacts({ ...facts, ...to }), field.current?.focus({ preventScroll: true }))

  const save = () => {
    field.current!.focus({ preventScroll: true })
    if (!text.trim()) return setSays('Write a title first')
    const id = nextId(board, project)
    change((now) => yours(add(now, 'you', { id, title: got.title || text.trim(), module: module ?? names[0], level: level ?? 0, due, note: '', steps: PLAN }, lane), id))
    setSays(`Added as ${id}`)
    setWritten('')
    setFacts({ lane: facts.lane, module: facts.module })
  }
  return (
    <div ref={box} className="co" role="group" aria-label="New task" onKeyDown={(e) => e.key === 'Escape' && close()} onPointerDownCapture={() => demo && use()} onFocusCapture={() => demo && use()}>
      <div className="co-head">
        <Plus size={15} /> <b>New task</b>
        <span key={`${added}${says}`} role="status">
          {demo && added ? (
            <>
              <Ring status="todo" size={13} /> Added as {task.id}
            </>
          ) : (
            says || `in ${project.name}`
          )}
        </span>
        <button type="button" aria-label="Close New task" title="Close" onClick={close}>
          <X size={16} />
        </button>
      </div>
      <div className="co-body">
        <div className="co-text">
          <p aria-hidden>
            {got.parts.map((part, i) => (part.fact ? <mark key={i}>{part.text}</mark> : part.text))}
            {demo && <i />}
            {!demo && !text && <span>Call the printer #{names[0]} !high friday</span>}
          </p>
          <textarea
            ref={field}
            aria-label="What needs to be done?"
            maxLength={90}
            readOnly={demo}
            tabIndex={demo ? -1 : 0}
            value={demo ? '' : text}
            onChange={(e) => (setWritten(e.target.value.replace(/\n/g, ' ')), setSays(''))}
            onKeyDown={(e) => e.key === 'Enter' && (e.preventDefault(), save())}
          />
        </div>
        <div className="co-foot">
          <Pick label="Status" items={LANES.map((to) => ({ name: NAMES[to], icon: <Ring status={to} />, on: to === lane, run: () => set({ lane: to }) }))}>
            <span data-on>
              <Ring status={lane} size={14} /> {NAMES[lane]}
            </span>
          </Pick>
          <Pick label="Module" items={names.map((name) => ({ name, on: name === module, run: () => set({ module: name }) }))}>
            <span data-on={!!module || undefined}>
              <Layers size={14} /> {module ?? 'Module'}
            </span>
          </Pick>
          <Pick label="Priority" items={[3, 2, 1].map((n) => ({ name: PRIORITY[n], icon: <Bars level={n} />, on: n === level, run: () => set({ level: n }) }))}>
            <span data-on={!!level || undefined}>
              <Bars level={level ?? 0} /> {level ? PRIORITY[level] : 'Priority'}
            </span>
          </Pick>
          <Pick label="Due date" items={['Today', 'Tomorrow', 'Friday', 'Monday'].map((name) => ({ name, on: dayOf(name) === due, run: () => set({ due: dayOf(name) }) }))}>
            <span data-on={due !== undefined || undefined}>
              <Calendar size={14} /> {due === undefined ? 'Due date' : due === TODAY ? 'Today' : day(due)}
            </span>
          </Pick>
          <button type="button" className="co-add" data-on={(demo ? still >= task.title.length && !added : !!text.trim()) || undefined} data-pressed={(demo && step === all + 1) || undefined} onClick={save}>
            Add task <CornerDownLeft size={14} />
          </button>
        </div>
      </div>
    </div>
  )
}
