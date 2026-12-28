import { useState } from 'react'
import { Check, ChevronLeft, MessageSquare, MousePointer2, Plus, Send, Square, Type, Workflow } from 'lucide-react'
import { AgentIcon, type Agent } from './AgentIcon'
import { Bars, Ring, type Status } from './bits'

// Three pages of the app, drawn here as the app draws them.

const TODAY: [Status, string, string, string, string][] = [
  ['todo', 'WEB-4', 'Fix the HTTPS redirect loop', '2 days late', 'late'],
  ['doing', 'WEB-7', 'Write the About page', 'Today', 'today'],
  ['review', 'WEB-14', 'Open Graph images for posts', 'Waiting for you', ''],
  ['review', 'WEB-10', 'Contact page copy', 'Waiting for you', ''],
]
const SINCE: [Status | 'design', string, string][] = [
  ['design', 'WEB-C1', 'Site map changed by claude'],
  ['design', 'WEB-P1', 'Landing page, calm hero added by claude'],
  ['doing', 'WEB-17', 'Redesign the pricing table'],
  ['done', 'WEB-20', 'Sitemap and robots.txt'],
  ['done', 'WEB-19', 'Set up the domain and DNS'],
  ['done', 'WEB-18', 'Fonts load without a flash'],
]

export function HomeLook() {
  return (
    <div className="lk lk-home">
      <h4>Good afternoon</h4>
      <p>Monday 28 December. 1 task is due today and 1 is late.</p>
      <div className="lk-agents">
        {[
          ['codex', 'Redesign the pricing table', 2, 4],
          ['claude', 'Write the About page', 1, 2],
        ].map(([agent, title, done, all]) => (
          <div key={agent}>
            <AgentIcon name={agent as Agent} size={16} />
            <span>
              <small>{agent} is working, started just now</small>
              {title}
            </span>
            <em>
              {done} of {all} steps
            </em>
            <u>
              <b style={{ width: `${(Number(done) / Number(all)) * 100}%` }} />
            </u>
            <button type="button" tabIndex={-1}>
              Open task
            </button>
          </div>
        ))}
      </div>
      <div className="lk-two">
        <section>
          <h5>
            Today <em>4</em>
          </h5>
          {TODAY.map(([status, id, title, says, tone]) => (
            <div key={id} className="lk-line">
              <Ring status={status} size={15} />
              <small>{id}</small>
              <span>{title}</span>
              <em className={tone && `lk-${tone}`}>{says}</em>
            </div>
          ))}
          <h5>
            Up next <em>3</em>
          </h5>
          <div className="lk-line">
            <Ring status="todo" size={15} />
            <small>HOME-2</small>
            <span>Book the movers</span>
            <em>Thursday</em>
          </div>
        </section>
        <section>
          <h5>
            Since yesterday <em>8</em>
          </h5>
          {SINCE.map(([kind, id, text]) => (
            <div key={id} className="lk-line">
              {kind === 'design' ? <Workflow size={15} /> : <Ring status={kind} size={15} />}
              <small>{id}</small>
              <span>{text}</span>
              <em>now</em>
            </div>
          ))}
        </section>
      </div>
    </div>
  )
}

const STEPS = ['Audit what each plan includes', 'Sketch two layouts', 'Build the comparison row', 'Check it at 360 px']
const TESTS = ['Three plans fit at 1280 px without scrolling', 'The middle plan is marked Most popular', 'Prices switch between monthly and yearly']

// A checklist that can be ticked, as in the app's notes.
function Checks({ items, start }: { items: string[]; start: number }) {
  const [ticked, setTicked] = useState(() => new Set(items.slice(0, start)))
  return (
    <ul className="lk-checks">
      {items.map((item) => (
        <li key={item}>
          <button
            type="button"
            role="checkbox"
            aria-checked={ticked.has(item)}
            onClick={() => {
              const next = new Set(ticked)
              if (!next.delete(item)) next.add(item)
              setTicked(next)
            }}
          >
            <i>{ticked.has(item) && <Check size={12} strokeWidth={3} />}</i>
            {item}
          </button>
        </li>
      ))}
    </ul>
  )
}

export function TaskLook() {
  return (
    <div className="lk lk-task">
      <div className="lk-top">
        <span>
          <ChevronLeft size={15} /> Tasks
        </span>
        <em>Saved</em>
        <b>
          <Send size={13} /> Hand off
        </b>
      </div>
      <div className="lk-body">
        <article>
          <small>WEB-17</small>
          <h4>Redesign the pricing table</h4>
          <p>The three plans read as one wall of text. Make the middle plan the obvious choice.</p>
          <Checks items={STEPS} start={2} />
          <pre>
            <small>css</small>
            <span>.plan--featured</span> {'{'} <i>transform</i>: scale(<u>1.04</u>);{'\n'}
            {'  '}
            <i>border-color</i>: var(--accent); {'}'}
          </pre>
          <h5>How to test</h5>
          <Checks items={TESTS} start={0} />
        </article>
        <aside>
          <div className="lk-held">
            <AgentIcon name="codex" /> codex is working <span>Take back</span>
          </div>
          <dl>
            <dt>Status</dt>
            <dd>
              <Ring status="doing" size={14} /> In Progress
            </dd>
            <dt>Priority</dt>
            <dd>
              <Bars level={3} /> High
            </dd>
            <dt>Due</dt>
            <dd>Dec 31</dd>
            <dt>Starts</dt>
            <dd>Dec 26</dd>
            <dt>Module</dt>
            <dd>Launch</dd>
            <dt>Label</dt>
            <dd>
              <i style={{ background: '#FF8FB1' }} /> Design
            </dd>
            <dt>Type</dt>
            <dd>Improvement</dd>
          </dl>
          <h5>Linked</h5>
          <div className="lk-link">
            <Workflow size={14} /> Landing page, calm hero <em>Prototype, draft</em>
          </div>
        </aside>
      </div>
    </div>
  )
}

const BOX = { fill: '#131418', stroke: 'rgba(255,255,255,.16)' }

export function DesignLook() {
  return (
    <div className="lk lk-design">
      <div className="lk-top">
        <span>
          <b className="lk-page">1</b> Site map <small>WEB-C1</small>
        </span>
        <em>
          <MessageSquare size={14} /> Comments 1
        </em>
        <b>
          <Send size={13} /> Hand off
        </b>
      </div>
      <div className="lk-canvas">
        <figure style={{ left: 28, top: 26, width: 640 }}>
          <figcaption>
            <Workflow size={13} /> Flowchart <em>Flow</em>
          </figcaption>
          <svg viewBox="0 0 640 150" role="img" aria-label="A flow from Visitor lands to Thank you">
            <g fill="none" stroke="rgba(255,255,255,.4)" strokeWidth="1.3">
              <path d="M92 75h36M222 75c20 0 14-42 40-42M222 75c20 0 14 42 40 42M344 33c26 0 18 42 44 42M344 117c26 0 18-42 44-42M476 75c20 0 14-40 40-40M476 75c20 0 14 40 40 40" />
            </g>
            <g {...BOX}>
              <rect x="6" y="58" width="86" height="34" rx="17" />
              <rect x="128" y="58" width="94" height="34" rx="8" />
              <rect x="262" y="16" width="82" height="34" rx="8" />
              <rect x="262" y="100" width="82" height="34" rx="8" />
              <path d="M432 53l44 22-44 22-44-22z" />
              <rect x="516" y="18" width="104" height="34" rx="8" />
              <rect x="516" y="98" width="104" height="34" rx="8" />
            </g>
            <g fill="#e9e7e2" fontSize="11" fontWeight="600" textAnchor="middle">
              <text x="49" y="79">Visitor lands</text>
              <text x="175" y="79">Home page</text>
              <text x="303" y="37">Case studies</text>
              <text x="303" y="121">About</text>
              <text x="432" y="79" fontSize="9.5">Wants to talk?</text>
              <text x="568" y="39">Contact form</text>
              <text x="568" y="119">Newsletter</text>
            </g>
          </svg>
        </figure>
        <figure style={{ left: 28, top: 262, width: 380 }}>
          <figcaption>
            <Workflow size={13} /> ER diagram <em>ER, 2 tables</em>
          </figcaption>
          <div className="lk-er">
            <table>
              <thead>
                <tr>
                  <td colSpan={3}>posts</td>
                </tr>
              </thead>
              <tbody>
                {[['id', 'uuid', 1], ['title', 'text', 0], ['slug', 'text', 0], ['published_at', 'timestamp', 0]].map(([name, type, key]) => (
                  <tr key={name}>
                    <th>{key ? 'PK' : ''}</th>
                    <td>{name}</td>
                    <td>{type}</td>
                  </tr>
                ))}
              </tbody>
            </table>
            <span>receives</span>
            <table>
              <thead>
                <tr>
                  <td colSpan={3}>messages</td>
                </tr>
              </thead>
              <tbody>
                {[['id', 'uuid', 1], ['post_id', 'uuid', 0], ['body', 'text', 0]].map(([name, type, key]) => (
                  <tr key={name}>
                    <th>{key ? 'PK' : ''}</th>
                    <td>{name}</td>
                    <td>{type}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        </figure>
        <figure className="lk-proto" style={{ left: 480, top: 250, width: 420 }}>
          <figcaption>
            <Square size={12} /> Landing page, calm hero <em>Version 1, draft</em>
          </figcaption>
          <div>
            <small>mira.design</small>
            <strong>Interfaces that feel calm, even when the work isn't.</strong>
            <p>Independent product designer. I help small teams ship software people enjoy opening.</p>
            <span>Start a project</span>
            <span>See the work</span>
            <mark>1</mark>
          </div>
        </figure>
        <div className="lk-note">
          <b>1</b> Make this button the only filled one.
        </div>
        <div className="lk-tools">
          <MousePointer2 size={15} />
          <Square size={15} />
          <Type size={15} />
          <Workflow size={15} />
          <Plus size={15} />
        </div>
      </div>
    </div>
  )
}
