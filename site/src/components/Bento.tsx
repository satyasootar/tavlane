import { useState, type CSSProperties, type ReactNode } from 'react'
import { Check, ChevronLeft, Copy, FileJson, FileSpreadsheet, Minus, Send, Square, UserRound, X } from 'lucide-react'
import { Button } from '@/stageshow/controls/Button'
import { Connector } from '@/stageshow/motion/Connector'
import { Count } from '@/stageshow/motion/Count'
import { Roll } from '@/stageshow/motion/Roll'
import { Toast } from '@/stageshow/parts/Toast'
import { Stage, type LookTokens } from '@/stageshow/stage'
import type { Act } from '@/stageshow/act'
import { AgentIcon } from './AgentIcon'
import { Bars, Ring, useWidth } from './bits'
import { Mark } from './Mark'

// The page's bento, built with the Stageshow kit (src/stageshow, MIT).
//
//   Tile      Kind        The one thing                      Moves
//   Review    Hero UI     you approve what an agent did      a cursor approves, then undoes
//   Backups   Object      14 daily copies, one behind other  they fan out once; one lifts under the pointer
//   Import    Diagram     three files run into one board     the lines draw, and tasks land
//   Finished  Chart       a block for each finished task     the blocks stack; a week reads out
//   Hand off  Component   the parts, and their word total    the boxes tick, then it is copied
//
// The app's window is drawn once, and only the first tile loops.

// The kit's parts in the page's own colors.
const LOOK: LookTokens = {
  '--ss-font': "'Geist Variable', sans-serif",
  '--ss-mono': 'var(--mono)',
  '--ss-accent': 'var(--t3)',
  '--ss-surface': '#19191c',
  '--ss-raised': '#1d1d21',
  '--ss-text-strong': '#e9e7e2',
  '--ss-text': '#b4b2ad',
}

// `on` starts a picture, and `done` is its last beat.
type On = { on: boolean; done: boolean }
const OFF: On = { on: false, done: false }
const ON: On = { on: true, done: true }
// Each tile starts a moment after the one before it, in reading order.
const after = (place: number) => async (a: Act<On>) => {
  await a.wait(350 + place * 110)
  await a.set({ on: true })
  await a.wait(1500)
  await a.set({ done: true })
}

function Tile({ area, lead, text, children }: { area: string; lead: string; text: string; children: ReactNode }) {
  return (
    <article className={`bn-tile bn-${area}`}>
      <p>
        <b>{lead}</b> {text}
      </p>
      {children}
    </article>
  )
}

// A picture as wide as its tile, drawn at its real size and pinned to the bottom.
function Picture({ height, place, label, draw }: { height: number; place: number; label: string; draw: (s: On, width: number) => ReactNode }) {
  const [ref, width] = useWidth()
  return (
    <div ref={ref} className="bn-picture" role="img" aria-label={label} style={{ height }}>
      {width > 0 && (
        <Stage<On> width={width} height={height} theme="dark" tokens={LOOK} initial={OFF} poster={ON} play="once" script={after(place)}>
          {(s) => draw(s, width)}
        </Stage>
      )}
    </div>
  )
}

/* ---------- Review ---------- */

type Reviewed = { done: boolean }

const review = async (a: Act<Reviewed>) => {
  await a.wait(1300)
  await a.click({ at: 'approve', x: 0.88, y: 0.72 })
  await a.set({ done: true })
  a.mark('approved')
  await a.wait(500)
  await a.move('rest')
  await a.wait(1900)
  await a.click({ at: 'undo', x: 0.8, y: 0.8 })
  await a.set({ done: false })
  a.mark('undone')
  await a.move('rest')
  await a.wait(700)
}

function ReviewWindow({ done, narrow }: { done: boolean; narrow: boolean }) {
  return (
    <div className="bn-app" data-narrow={narrow || undefined}>
      <div className="bn-bar">
        <ChevronLeft size={15} /> Tasks
        <span className="bn-caption">
          <Minus size={13} />
          <Square size={11} />
          <X size={14} />
        </span>
      </div>
      <div className="bn-task">
        <div className="bn-text">
          <small>WEB-21</small>
          <strong>Shorten the signup form</strong>
          <span className="bn-note">Ask for an email and a password. The rest can wait until the first project.</span>
          <em>How to test</em>
          {['Signing up takes two fields', 'An old invite link still works', 'The form fits on a phone'].map((step) => (
            <span key={step} className="bn-step">
              <i>
                <Check size={11} strokeWidth={3} />
              </i>
              {step}
            </span>
          ))}
          <span className="bn-rest" data-target="rest" />
        </div>
        <div className="bn-side">
          <div className="bn-answer" data-done={done || undefined}>
            <span className="bn-head">
              <Ring status={done ? 'done' : 'review'} size={16} />
              <Roll variant="fade">{done ? 'This task is done' : 'Ready for you to check'}</Roll>
            </span>
            <span className="bn-by">
              <AgentIcon name="claude" /> claude finished 4 minutes ago.
            </span>
            <span className="bn-buttons">
              <span inert={done}>
                <Button>Send back</Button>
                <Button variant="primary" icon={<Check strokeWidth={2.4} />} data-target="approve">
                  Approve
                </Button>
              </span>
              <span inert={!done}>
                <Button icon={<Send />}>Hand off</Button>
              </span>
            </span>
          </div>
          <dl>
            <dt>Status</dt>
            <dd>
              <Ring status={done ? 'done' : 'review'} />
              <Roll>{done ? 'Done' : 'Review'}</Roll>
            </dd>
            <dt>Priority</dt>
            <dd>
              <Bars level={3} /> High
            </dd>
            <dt>Due</dt>
            <dd>Friday</dd>
            <dt>Module</dt>
            <dd>Accounts</dd>
          </dl>
        </div>
      </div>
      <div className="bn-toast">
        <Toast
          show={done}
          icon={<Ring status="done" size={15} />}
          action={
            <span data-target="undo" data-cursor="pointer">
              Undo
            </span>
          }
        >
          WEB-21 is done
        </Toast>
      </div>
    </div>
  )
}

function Review() {
  const [ref, width] = useWidth()
  const narrow = width < 640
  const height = narrow ? 456 : 350
  return (
    <Tile area="review" lead="The last word is yours." text="When an agent finishes, its task waits for you. Approve it, or send it back and say what is missing.">
      <div
        ref={ref}
        className="bn-picture"
        role="img"
        aria-label="A task that claude finished. You press Approve, it moves to Done, and Undo takes that back."
        style={{ height }}
      >
        {width > 0 && (
          <Stage<Reviewed>
            key={String(narrow)}
            width={width}
            height={height}
            theme="dark"
            tokens={LOOK}
            initial={{ done: false }}
            poster={{ done: true }}
            script={review}
            cursor={{ at: 'rest', style: 'arrow' }}
          >
            {(s) => <ReviewWindow done={s.done} narrow={narrow} />}
          </Stage>
        )}
      </div>
    </Tile>
  )
}

/* ---------- Backups ---------- */

const DAY = (year: number, month: number, day: number) => new Date(year, month, day).toLocaleDateString('en-US', { month: 'short', day: 'numeric' })

// The oldest is painted first, so each newer copy lies in front of it.
const copies = ({ on }: On) => (
  <div className="bn-copies" data-on={on || undefined}>
    {Array.from({ length: 14 }, (_, i) => 13 - i).map((age) => (
      <span key={age} className="bn-copy" style={{ '--age': age } as CSSProperties}>
        <span>
          <small>{DAY(2026, 11, 28 - age)}</small>
          {age === 0 && (
            <span className="bn-number">
              <Count value={on ? 14 : 1} duration={1100} /> <em>days</em>
            </span>
          )}
        </span>
      </span>
    ))}
  </div>
)

/* ---------- Import ---------- */

const FILES = [
  ['jira.csv', FileSpreadsheet],
  ['linear.csv', FileSpreadsheet],
  ['github.json', FileJson],
] as const
const FILE = { left: 28, top: 52, width: 134, height: 46, step: 66 }
const LANDED = [
  ['todo', 'Dark mode'],
  ['doing', 'Sign-up bug'],
  ['todo', 'New icons'],
  ['done', ''],
  ['todo', ''],
  ['done', ''],
] as const

const importing = ({ on }: On, width: number) => {
  const left = Math.max(202, width * 0.54)
  const middle = FILE.top + FILE.step + FILE.height / 2
  return (
    <>
      <div className="bn-board" data-on={on || undefined} style={{ left }}>
        <strong>
          <Mark size={18} />
          <span>
            <Count value={on ? 128 : 0} duration={1400} /> tasks
          </span>
        </strong>
        {LANDED.map(([status, title], i) => (
          <span key={i} className="bn-landed" style={{ '--i': i } as CSSProperties}>
            <Ring status={status} size={15} />
            {title || <i style={{ width: 60 + ((i * 37) % 40) }} />}
          </span>
        ))}
      </div>
      {FILES.map(([name, Icon], i) => (
        <span key={name} className="bn-file" style={{ left: FILE.left, top: FILE.top + i * FILE.step, width: FILE.width, height: FILE.height }}>
          <Icon size={16} /> {name}
        </span>
      ))}
      {FILES.map(([name], i) => (
        <Connector
          key={name}
          route="curve"
          dots={i === 1 ? 'end' : 'none'}
          show={on}
          from={{ x: FILE.left + FILE.width, y: FILE.top + i * FILE.step + FILE.height / 2 }}
          to={{ x: left, y: middle }}
        />
      ))}
    </>
  )
}

/* ---------- Finished ---------- */

// Twelve weeks from Monday 12 October, and who finished what they add up to.
const WEEKS = [2, 3, 1, 4, 3, 5, 2, 4, 3, 5, 4, 6]
const GAP = 5

function Finished({ on, width }: { on: boolean; width: number }) {
  // The week under the pointer, or this one.
  const [week, setWeek] = useState(WEEKS.length - 1)
  const cell = (width - 56 + GAP) / WEEKS.length - GAP
  return (
    <div className="bn-weeks" data-on={on || undefined} style={{ '--cell': `${cell}px`, '--gap': `${GAP}px` } as CSSProperties}>
      <span className="bn-now">
        <b>{WEEKS[week]}</b> {week === WEEKS.length - 1 ? 'this week' : `in the week of ${DAY(2026, 9, 12 + week * 7)}`}
      </span>
      <div className="bn-columns" onPointerLeave={() => setWeek(WEEKS.length - 1)}>
        {WEEKS.map((count, i) => (
          <span key={i} data-chosen={i === week || undefined} onPointerEnter={() => setWeek(i)}>
            {Array.from({ length: count }, (_, n) => (
              <i key={n} style={{ '--wait': `${i * 45 + n * 55}ms` } as CSSProperties} />
            ))}
          </span>
        ))}
      </div>
      <div className="bn-months">
        <span>Oct</span>
        <span>Nov</span>
        <span>Dec</span>
      </div>
      <div className="bn-makers">
        <span>
          <AgentIcon name="claude" size={16} /> 18
        </span>
        <span>
          <AgentIcon name="codex" size={16} /> 11
        </span>
        <span>
          <UserRound size={16} /> 13
        </span>
      </div>
    </div>
  )
}

/* ---------- Hand off ---------- */

const PARTS: [string, number][] = [
  ['Task and checklist', 212],
  ['Project brief', 340],
  ['How to test', 48],
  ['Linked designs', 548],
]

const handOff = ({ on, done }: On) => (
  <div className="bn-hand" data-on={on || undefined}>
    <strong>Hand off WEB-9</strong>
    {PARTS.map(([name, words], i) => (
      <span key={name} className="bn-part" style={{ '--i': i } as CSSProperties}>
        <i>
          <Check size={11} strokeWidth={3} />
        </i>
        {name}
        <small>{words} words</small>
      </span>
    ))}
    <span className="bn-total">
      <span>
        <Count value={on ? PARTS.reduce((sum, [, words]) => sum + words, 0) : 0} duration={1100} /> words
      </span>
      <Button variant="primary" icon={done ? <Check strokeWidth={2.4} /> : <Copy />} style={{ minWidth: 128 }}>
        {done ? 'Copied' : 'Copy context'}
      </Button>
    </span>
    <span className="bn-markdown">
      # WEB-9 Write the pricing page
    </span>
  </div>
)

export function Bento() {
  return (
    <div className="bn">
      <div className="bn-grid">
        <Review />
        <Tile area="backups" lead="Backed up every day." text="The newest copies stay beside your data, as plain JSON.">
          <Picture height={340} place={1} label="14 daily backups, one behind the other" draw={copies} />
        </Tile>
        <Tile area="import" lead="Bring your backlog." text="Start from a CSV out of Jira or Linear, or JSON from GitHub.">
          <Picture height={300} place={2} label="Three files, from Jira, Linear, and GitHub, become 128 tasks on one board" draw={importing} />
        </Tile>
        <Tile area="finished" lead="See what got done." text="Insights counts the finished tasks, week by week, and who finished them.">
          <Picture height={300} place={3} label="42 finished tasks in twelve weeks, 6 of them this week: 18 by Claude, 11 by Codex, and 13 by you" draw={(s, width) => <Finished on={s.on} width={width} />} />
        </Tile>
        <Tile area="handoff" lead="Pass a task on." text="Pick what an agent should read, and copy it as one text.">
          <Picture height={300} place={4} label="The Hand off window: four parts, 1,148 words, copied" draw={handOff} />
        </Tile>
      </div>
    </div>
  )
}
