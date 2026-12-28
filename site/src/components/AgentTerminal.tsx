import { useEffect, useState } from 'react'
import { AgentIcon } from './AgentIcon'
import { REDUCED, Ring, useInView, type Status } from './bits'

// One task's life as an agent sees it: the command, the answer, and what the
// window shows at that moment.
const STEPS: { run: string; answer: string; status: Status; says: string }[] = [
  {
    run: 'tavlane claim WEB --agent claude',
    answer: '{ "id": "WEB-12", "lane": "In Progress", "agent": "claude" }',
    status: 'doing',
    says: 'claude claimed it',
  },
  {
    run: 'tavlane edit WEB-12 --append-notes "Fixed in the footer component."',
    answer: '{ "id": "WEB-12", "changed": ["notes"] }',
    status: 'doing',
    says: 'claude added to the notes',
  },
  {
    run: 'tavlane move WEB-12 Review',
    answer: '{ "id": "WEB-12", "lane": "Review" }',
    status: 'review',
    says: 'claude moved it to Review',
  },
]
const LANE: Record<Status, string> = { todo: 'To Do', doing: 'In Progress', review: 'Review', done: 'Done' }

export function AgentTerminal() {
  const [box, seen] = useInView<HTMLDivElement>(0.5)
  const [started, setStarted] = useState(false)
  // `done` steps are finished; `typed` characters of the next one are written.
  const [done, setDone] = useState(REDUCED ? STEPS.length : 0)
  const [typed, setTyped] = useState(0)

  useEffect(() => {
    if (seen) setStarted(true)
  }, [seen])

  useEffect(() => {
    if (!started || done >= STEPS.length) return
    const line = STEPS[done].run
    const timer = setTimeout(
      () => (typed < line.length ? setTyped(typed + 1) : (setDone(done + 1), setTyped(0))),
      typed === 0 ? 700 : typed < line.length ? 22 : 450,
    )
    return () => clearTimeout(timer)
  }, [started, done, typed])

  const status = done ? STEPS[done - 1].status : 'todo'
  const finished = done >= STEPS.length

  return (
    <div ref={box} className="at">
      <div className="at-term slab">
        <div className="at-bar">
          <i />
          <i />
          <i />
          <span>terminal</span>
        </div>
        <pre>
          {STEPS.slice(0, done + 1).map((step, i) => (
            <span key={i}>
              <b>$ </b>
              {i < done ? step.run : step.run.slice(0, typed)}
              {i === done && <u className="at-caret" />}
              {'\n'}
              {i < done && <em>{step.answer + '\n'}</em>}
            </span>
          ))}
          {finished && (
            <span>
              <b>$ </b>
              <u className="at-caret" />
            </span>
          )}
        </pre>
        {finished && !REDUCED && (
          <button type="button" className="at-again" onClick={() => (setDone(0), setTyped(0))}>
            Run it again
          </button>
        )}
      </div>
      <div className="at-task slab" aria-live="polite">
        <div className="at-id">WEB-12</div>
        <h3>Fix the footer links</h3>
        <div className="at-facts">
          <span key={status} className="at-pop">
            <Ring status={status} /> {LANE[status]}
          </span>
          <span>
            <i style={{ background: '#F2665C' }} /> Bug
          </span>
          <span>High</span>
        </div>
        {status === 'doing' && (
          <div className="at-held at-pop">
            <AgentIcon name="claude" /> claude is working on this <span>Take back</span>
          </div>
        )}
        {status === 'review' && <div className="at-held at-wait at-pop">claude finished it. It waits for you.</div>}
        <p>Two links in the footer go to pages that moved.</p>
        {done >= 2 && <p className="at-pop">Fixed in the footer component.</p>}
        <div className="at-history">
          History
          <ol>
            <li>You added the task</li>
            {STEPS.slice(0, done).map((step) => (
              <li key={step.says} className="at-pop">
                {step.says}
              </li>
            ))}
          </ol>
        </div>
      </div>
    </div>
  )
}
