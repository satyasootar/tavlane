import { day, type End } from '@/lib/board'
import { useEffect, useLayoutEffect, useRef, useState, type ReactNode } from 'react'

export const REDUCED = typeof matchMedia === 'function' && matchMedia('(prefers-reduced-motion: reduce)').matches

export type Status = 'todo' | 'doing' | 'review' | 'done'

// The app's status ring: empty, half, three quarters, a tick.
export function Ring({ status, size = 14 }: { status: Status; size?: number }) {
  const color = { todo: '#8E94A3', doing: '#F2A25C', review: '#4CC3D9', done: '#4FBF7A' }[status]
  const part = { todo: 0, doing: 0.5, review: 0.75, done: 1 }[status]
  return (
    <svg className="status-ring" width={size} height={size} viewBox="0 0 16 16" aria-hidden>
      <circle cx="8" cy="8" r="6.2" fill={status === 'done' ? color : 'none'} stroke={color} strokeWidth="1.6" />
      {status !== 'done' && part > 0 && (
        <circle
          cx="8"
          cy="8"
          r="2"
          fill="none"
          stroke={color}
          strokeWidth="4"
          strokeDasharray={`${part * 12.57} 12.57`}
          transform="rotate(-90 8 8)"
        />
      )}
      {status === 'done' && <path d="M5 8.2l2.1 2.1L11.2 6" fill="none" stroke="#07090E" strokeWidth="1.8" />}
    </svg>
  )
}

// The app's priority mark: three bars, the first `level` of them lit.
export function Bars({ level }: { level: number }) {
  return (
    <svg className="bars" width="12" height="12" viewBox="0 0 12 12" aria-hidden>
      {[0, 1, 2].map((n) => (
        <rect key={n} x={n * 4.5} y={8 - n * 3.5} width="3" height={4 + n * 3.5} rx="0.8" opacity={n < level ? 1 : 0.28} />
      ))}
    </svg>
  )
}

export function useWidth() {
  const ref = useRef<HTMLDivElement>(null)
  const [width, setWidth] = useState(0)
  useEffect(() => {
    const seen = new ResizeObserver(([entry]) => setWidth(entry.contentRect.width))
    seen.observe(ref.current!)
    return () => seen.disconnect()
  }, [])
  return [ref, width] as const
}

// The fill behind the chosen tab is one element that slides (.pill-tabs): this
// says where the chosen tab is, again when it or the tabs' sizes change.
export function useTabPill(chosen: unknown) {
  const ref = useRef<HTMLDivElement>(null)
  useLayoutEffect(() => {
    const list = ref.current!
    const place = () => {
      const tab = list.querySelector<HTMLElement>('[aria-selected="true"]')!
      list.style.setProperty('--x', `${tab.offsetLeft}px`)
      list.style.setProperty('--w', `${tab.offsetWidth}px`)
    }
    const sized = new ResizeObserver(place)
    for (const tab of list.children) sized.observe(tab)
    place()
    return () => sized.disconnect()
  }, [chosen])
  return ref
}

// A drawing of a fixed width, zoomed to the room it has. Zoom, not a
// transform: the text is laid out again at the new size and stays sharp.
// Below `least` it would be too small to read, so it scrolls sideways.
export const fitZoom = (room: number, width: number, least = 0.62) => (room ? Math.max(least, room / width) : 1)

export function Fit({ width, children }: { width: number; children: ReactNode }) {
  const [ref, room] = useWidth()
  return (
    <div ref={ref} className="fit">
      <div style={{ width, zoom: fitZoom(room, width) }}>{children}</div>
    </div>
  )
}

export function useInView<T extends Element>(amount = 0.4) {
  const ref = useRef<T>(null)
  const [seen, setSeen] = useState(false)
  useEffect(() => {
    const watch = new IntersectionObserver(([entry]) => setSeen(entry.isIntersecting), { threshold: amount })
    watch.observe(ref.current!)
    return () => watch.disconnect()
  }, [amount])
  return [ref, seen] as const
}

export function copy(text: string) {
  return navigator.clipboard.writeText(text)
}

// A command with a button that copies it and says so. `line` keeps it on one
// line: where there is no room its end is cut, and Copy still takes all of it.
/** `copies` is what Copy gives when that is more than the line shown. */
export function Command({ text, copies = text, line }: { text: string; copies?: string; line?: boolean }) {
  const [copied, setCopied] = useState(false)
  return (
    <div className={line ? 'command command-line' : 'command'}>
      <code title={line ? copies : undefined}>{text}</code>
      <button
        type="button"
        onClick={() => copy(copies).then(() => (setCopied(true), setTimeout(() => setCopied(false), 1600)))}
      >
        {copied ? 'Copied' : 'Copy'}
      </button>
    </div>
  )
}

// A timeline bar's two ends, to pull its first or its last day by.
export const Ends = () => (
  <>
    <i className="bar-end" data-end="start" />
    <i className="bar-end" data-end="due" />
  </>
)
export const endOf = (e: { target: EventTarget }) => (e.target as HTMLElement).dataset.end as End | undefined
// Its dates, over the end that is pulled.
export function BarTag({ x, y, width, room, dates: [start, due], end }: { x: number; y: number; width: number; room: number; dates: [number, number]; end?: End }) {
  const left = Math.max(0, Math.min(room - 136, end === 'due' ? x + width - 136 : x))
  return (
    <div className="bar-tag" style={{ translate: `${left}px ${y - 30}px` }}>
      {start === due ? day(due) : `${day(start)} to ${day(due)}`}
    </div>
  )
}
