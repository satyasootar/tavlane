import { Home, Layers, LayoutGrid, SquareCheck, Workflow } from 'lucide-react'
import { useRef, useState, type CSSProperties, type KeyboardEvent, type PointerEvent } from 'react'
import { toHex, toHsb } from '@/lib/color'
import { PROJECTS, type Colors } from '@/lib/projects'

// How far from the field's middle its strongest colors are, in parts of its size.
const REACH = 0.44

const ROWS = [
  ['Home', Home],
  ['Overview', LayoutGrid],
  ['Tasks', SquareCheck],
  ['Design', Workflow],
  ['Modules', Layers],
] as const

// The three projects' windows, each in its theme, and the app's theme editor for
// the one that is chosen. The field is the app's: the angle is the hue, the
// distance from the middle how strong it is. What is set here is the whole page's.
export function ThemeStage({ project, pick, colors, change }: { project: number; pick: (project: number) => void; colors: Colors; change: (colors: Colors) => void }) {
  const [held, setHeld] = useState(0)
  const [grain, setGrain] = useState(9)
  const field = useRef<HTMLDivElement>(null)
  // A gray has no hue of its own: each handle keeps the angle it was left at.
  const hues = useRef([0, 0, 0])
  const glass = colors.slice(0, 3)
  const spots = glass.map((hex, i) => {
    const [hue, strength, bright] = toHsb(hex)
    if (strength > 0.02) hues.current[i] = hue
    const angle = hues.current[i] * 2 * Math.PI
    return { hex, strength, bright, x: 0.5 + Math.cos(angle) * strength * REACH, y: 0.5 + Math.sin(angle) * strength * REACH }
  })

  const set = (i: number, hue: number, strength: number) => {
    hues.current[i] = (hue + 1) % 1
    const next = [...colors] as Colors
    next[i] = toHex([hues.current[i], Math.min(1, Math.max(0, strength)), spots[i].bright])
    // The accent is the first color, light enough to read on the page.
    next[3] = toHex([hues.current[0], Math.min(0.36, toHsb(next[0])[1]), 1])
    change(next)
  }
  const place = (e: PointerEvent) => {
    const box = field.current!.getBoundingClientRect()
    return [(e.clientX - box.left) / box.width, (e.clientY - box.top) / box.height]
  }
  const drag = (i: number, e: PointerEvent) => {
    const [x, y] = place(e).map((n) => n - 0.5)
    set(i, Math.atan2(y, x) / (2 * Math.PI), Math.hypot(x, y) / REACH)
  }
  const down = (e: PointerEvent<HTMLDivElement>) => {
    const [x, y] = place(e)
    const far = spots.map((spot) => Math.hypot(spot.x - x, spot.y - y))
    const nearest = far.indexOf(Math.min(...far))
    e.preventDefault()
    e.currentTarget.setPointerCapture(e.pointerId)
    e.currentTarget.querySelectorAll('button')[nearest].focus({ preventScroll: true, focusVisible: false } as FocusOptions)
    setHeld(nearest)
    drag(nearest, e)
  }
  const key = (i: number, e: KeyboardEvent) => {
    const turn = { ArrowRight: 0.02, ArrowLeft: -0.02 }[e.key]
    const pull = { ArrowUp: 0.05, ArrowDown: -0.05 }[e.key]
    if (!turn && !pull) return
    e.preventDefault()
    set(i, hues.current[i] + (turn ?? 0), spots[i].strength + (pull ?? 0))
  }

  return (
    <div className="ts">
      {PROJECTS.map(({ name, icon: Icon, colors: own, black }, i) => {
        const [t1, t2, , t3] = i === project ? colors : own
        return (
          <button
            key={name}
            type="button"
            className="ts-window"
            aria-pressed={i === project}
            aria-label={`Theme of ${name}`}
            data-black={(black && (i !== project || colors === own)) || undefined}
            style={{ '--t1': t1, '--t2': t2, '--t3': t3 } as CSSProperties}
            onClick={() => pick(i)}
          >
            <span className="ts-side">
              <b>
                <Icon size={15} /> {name}
              </b>
              {ROWS.map(([row, RowIcon]) => (
                <span key={row} data-on={row === 'Tasks' || undefined}>
                  <RowIcon size={15} /> {row}
                </span>
              ))}
            </span>
            <span className="ts-page">
              {[64, 44, 56, 38, 60].map((width) => (
                <span key={width}>
                  <i style={{ width }} />
                  <i />
                </span>
              ))}
            </span>
          </button>
        )
      })}
      <div className="ts-editor" role="group" aria-label="Theme editor">
        <h3>Theme of {PROJECTS[project].name}</h3>
        <div
          ref={field}
          className="ts-field"
          onPointerDown={down}
          onPointerMove={(e) => e.currentTarget.hasPointerCapture(e.pointerId) && drag(held, e)}
        >
          <svg viewBox="0 0 100 100" preserveAspectRatio="none" aria-hidden>
            <polygon points={spots.map((spot) => `${spot.x * 100},${spot.y * 100}`).join(' ')} />
          </svg>
          {spots.map((spot, i) => (
            <button
              key={i}
              type="button"
              role="slider"
              aria-label={`Color ${i + 1}: left and right change the hue, up and down the strength`}
              aria-valuemin={0}
              aria-valuemax={360}
              aria-valuenow={Math.round(hues.current[i] * 360)}
              aria-valuetext={`${spot.hex}, ${Math.round(spot.strength * 100)}% strong`}
              data-held={held === i || undefined}
              onFocus={() => setHeld(i)}
              onKeyDown={(e) => key(i, e)}
              style={{ left: `${spot.x * 100}%`, top: `${spot.y * 100}%`, background: spot.hex }}
            />
          ))}
        </div>
        <label className="ts-grain">
          Grain
          <input
            type="range"
            min={0}
            max={24}
            value={grain}
            style={{ '--at': `${(grain / 24) * 100}%` } as CSSProperties}
            onChange={(e) => {
              setGrain(+e.target.value)
              document.documentElement.style.setProperty('--grain', String(+e.target.value / 100))
            }}
          />
        </label>
      </div>
    </div>
  )
}
