import { useState, type CSSProperties, type ReactNode } from 'react'
import { Command, useInView, useTabPill } from './bits'

// What is in the one file, as plates that lift off it when it comes into view.
const LAYERS: { name: string; text: string; art: ReactNode }[] = [
  {
    name: 'Projects',
    text: 'Columns, modules, and labels',
    art: (
      <>
        <rect className="on" x="36" y="36" width="104" height="104" rx="14" />
        <rect x="160" y="36" width="104" height="104" rx="14" />
        <rect x="36" y="160" width="104" height="104" rx="14" />
        <rect x="160" y="160" width="104" height="104" rx="14" />
      </>
    ),
  },
  {
    name: 'Tasks',
    text: 'Notes, dates, and how to test',
    art: [3, 2, 4].map((count, lane) =>
      Array.from({ length: count }, (_, i) => (
        <rect key={`${lane}-${i}`} className={lane === 1 && i === 0 ? 'on' : ''} x={32 + lane * 82} y={36 + i * 60} width="72" height="50" rx="7" />
      )),
    ),
  },
  {
    name: 'History',
    text: 'Every change, and who made it',
    art: [170, 120, 190, 90, 150].map((width, i) => (
      <g key={width}>
        <circle className={i === 0 ? 'on' : ''} cx="48" cy={52 + i * 49} r="11" />
        <rect x="78" y={43 + i * 49} width={width} height="18" rx="5" />
      </g>
    )),
  },
  {
    name: 'Diagrams',
    text: 'Flows and database tables',
    art: (
      <>
        <path d="M108 77H192M228 112V188M192 223H108" />
        <rect className="on" x="36" y="50" width="72" height="54" rx="8" />
        <rect x="192" y="42" width="72" height="70" rx="8" />
        <rect x="192" y="188" width="72" height="70" rx="8" />
        <rect x="36" y="196" width="72" height="54" rx="8" />
      </>
    ),
  },
]

const PLACES = {
  Windows: '%APPDATA%\\Tavlane\\Tavlane.sqlite',
  macOS: '~/Library/Application Support/Tavlane/Tavlane.sqlite',
  Linux: '~/.local/share/Tavlane/Tavlane.sqlite',
}
type System = keyof typeof PLACES

export function DataStack() {
  const [stack, seen] = useInView<HTMLDivElement>(0.45)
  const [system, setSystem] = useState<System>('Windows')
  const tabs = useTabPill(system)
  return (
    <>
      <div className="ds">
        <div>
          <h2>
            One file, on your computer. <span>Nothing to sign up for, and nothing leaves your machine.</span>
          </h2>
          <div className="ds-place">
            <div ref={tabs} className="look-tabs pill-tabs" role="tablist" aria-label="Where the file is">
              {(Object.keys(PLACES) as System[]).map((name) => (
                <button key={name} type="button" role="tab" aria-selected={name === system} onClick={() => setSystem(name)}>
                  {name}
                </button>
              ))}
            </div>
            <Command key={system} text={PLACES[system]} />
          </div>
        </div>
        <div ref={stack} className="ds-stack" data-open={seen || undefined}>
          <div className="ds-layer ds-file" style={{ '--up': 0 } as CSSProperties}>
            <div className="ds-plate">Tavlane.sqlite</div>
          </div>
          {LAYERS.map((_, i) => {
            // The lowest plate is painted first, so the ones above cover it.
            const { name, text, art } = LAYERS[LAYERS.length - 1 - i]
            return (
              <div key={name} className="ds-layer" style={{ '--up': i + 1 } as CSSProperties}>
                <div className="ds-plate">
                  <svg viewBox="0 0 300 300" aria-hidden>
                    {art}
                  </svg>
                </div>
                <p>
                  <b>{name}</b>
                  <span>{text}</span>
                </p>
              </div>
            )
          })}
        </div>
      </div>
      <dl className="ds-facts">
        <div>
          <dt>No account</dt>
          <dd>Install it and start a project. That is the whole setup.</dd>
        </div>
        <div>
          <dt>No cloud</dt>
          <dd>Nothing is sent unless you set up a connector. The app only checks for new releases, and you can turn that off.</dd>
        </div>
        <div>
          <dt>No lock-in</dt>
          <dd>Export everything, or one project, as JSON whenever you like.</dd>
        </div>
      </dl>
    </>
  )
}
