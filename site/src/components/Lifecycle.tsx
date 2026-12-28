import { useEffect, useState, type CSSProperties } from 'react'
import { AgentIcon } from './AgentIcon'
import { Bars, REDUCED, Ring, useInView, type Status } from './bits'

// One ticket's life: a card goes along a line, and what happened to it stays
// written under each stop, as the app's History keeps it.
const STOPS: { status: Status; title: string; text: string; history: string }[] = [
  { status: 'todo', title: 'You write it', text: 'The title is enough: it sets the module, the priority, and the day.', history: 'You added the task' },
  { status: 'doing', title: 'An agent claims it', text: 'It moves to In Progress, and no other agent can take it.', history: 'claude claimed it' },
  { status: 'doing', title: 'The work gets done', text: 'Steps are ticked off, and notes say what changed.', history: 'claude ticked off 3 steps' },
  { status: 'review', title: 'It waits for you', text: 'The task sits in Review, with a list of what to test.', history: 'claude moved it to Review' },
  { status: 'done', title: 'You approve it', text: 'Or send it back with a note. Its whole history stays.', history: 'You moved it to Done' },
]
const SAYS = ['', 'claude is working', 'claude is working', 'claude finished it. Waiting for you', 'You approved it']
// What plays: the stop, and how long it stays. The first has two parts (typed,
// then filed), and the last lets the card leave before the line starts again.
const PLAY = [
  { stop: 0, typed: true, for: 1900 },
  { stop: 0, for: 1800 },
  { stop: 1, for: 2300 },
  { stop: 2, for: 2900 },
  { stop: 3, for: 2500 },
  { stop: 4, for: 3600 },
  { stop: 4, gone: true, for: 450 },
]

export function Lifecycle() {
  const [box, seen] = useInView<HTMLDivElement>(0.35)
  const [at, setAt] = useState(REDUCED ? 5 : 0)
  // A stop that was clicked stays until another is.
  const [held, setHeld] = useState(REDUCED)
  const { stop, typed, gone, for: stays } = PLAY[at]

  useEffect(() => {
    if (!seen || held) return
    const timer = setTimeout(() => setAt((at + 1) % PLAY.length), stays)
    return () => clearTimeout(timer)
  }, [seen, held, at, stays])

  const { status } = STOPS[stop]
  return (
    <div ref={box} className="lc" data-gone={gone || undefined} data-first={at === 0 || undefined} style={{ '--at': stop } as CSSProperties}>
      <div className="lc-road" aria-hidden>
        <div className="lc-card">
          <span className="lc-id">
            WEB-24 <Ring status={status} size={16} />
          </span>
          <b>
            Add a dark mode switch
            <span className="lc-typed" data-on={typed || undefined}>
              {' '}
              <mark>#Launch</mark> <mark>!high</mark> <mark>friday</mark>
            </span>
          </b>
          <span className="lc-row" data-on={!typed || undefined}>
            <span className="lc-facts">
              <span>Launch</span>
              <span>
                <Bars level={3} /> High
              </span>
              <span>Friday</span>
            </span>
          </span>
          <span className="lc-row" data-on={stop > 0 || undefined} data-working={stop < 3 || undefined}>
            <span className="lc-says">
              {stop < 4 && <AgentIcon name="claude" />}
              <span key={SAYS[stop]}>{SAYS[stop]}</span>
            </span>
          </span>
          <span className="lc-row" data-on={stop === 2 || undefined}>
            <span className="lc-steps">
              <u>
                <i />
              </u>
              3 steps
            </span>
          </span>
        </div>
      </div>
      <ol>
        {STOPS.map((s, i) => (
          <li key={s.title} data-past={(i <= stop && !gone) || undefined}>
            <button
              type="button"
              aria-current={i === stop ? 'step' : undefined}
              onClick={() => (setHeld(true), setAt(i + 1))}
            >
              <span className="lc-stop">
                <Ring status={s.status} size={20} />
              </span>
              <strong>{s.title}</strong>
              <span>{s.text}</span>
              <small>{s.history}</small>
            </button>
          </li>
        ))}
      </ol>
    </div>
  )
}
