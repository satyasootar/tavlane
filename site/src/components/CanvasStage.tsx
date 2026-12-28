import { useEffect, useRef, useState, type CSSProperties, type PointerEvent } from 'react'
import { KeyRound, MessageSquare, Minus, Plus, RotateCcw } from 'lucide-react'
import { copy, REDUCED, useInView, useTabPill, useWidth } from './bits'

type Side = 't' | 'r' | 'b' | 'l'
type Box = { x: number; y: number; w: number; h: number }
type Node = Box & { id: string } & (
    | { kind: 'start' | 'step' | 'choice' | 'note'; text: string }
    | { kind: 'table'; text: string; rows: [name: string, type: string, key?: 'pk' | 'fk'][] }
  )
type Edge = { from: string; to: string; sides: [Side, Side]; label?: string; bend?: number; ends?: ['one', 'one' | 'many'] }

const table = (id: string, x: number, y: number, rows: (Node & { kind: 'table' })['rows']): Node => ({
  id, x, y, w: 200, h: 38 + rows.length * 28, kind: 'table', text: id, rows,
})

// One page of the app's Design tab: a flow, the tables under it, and a
// prototype. All places are in the page's own units.
const FLOW = { x: 0, y: 30, w: 1180, h: 330 }
const TABLES = { x: 0, y: 420, w: 770, h: 390 }
const SCREEN = { x: 810, y: 420, w: 370, h: 390 }

const NODES: Node[] = [
  { id: 'cart', kind: 'start', text: 'Open the cart', x: 36, y: 158, w: 140, h: 56 },
  { id: 'address', kind: 'step', text: 'Enter address', x: 232, y: 158, w: 140, h: 56 },
  { id: 'pay', kind: 'step', text: 'Pay by card', x: 428, y: 158, w: 130, h: 56 },
  { id: 'paid', kind: 'choice', text: 'Paid?', x: 616, y: 124, w: 132, h: 124 },
  { id: 'receipt', kind: 'step', text: 'Send receipt', x: 826, y: 92, w: 134, h: 56 },
  { id: 'pack', kind: 'start', text: 'Pack the order', x: 1010, y: 92, w: 140, h: 56 },
  { id: 'retry', kind: 'step', text: 'Try another card', x: 826, y: 238, w: 150, h: 56 },
  table('customers', 30, 466, [['id', 'uuid', 'pk'], ['name', 'text'], ['email', 'text']]),
  table('orders', 285, 466, [['id', 'uuid', 'pk'], ['customer_id', 'uuid', 'fk'], ['total', 'int'], ['placed_at', 'date']]),
  table('order_items', 540, 466, [['order_id', 'uuid', 'pk'], ['product_id', 'uuid', 'pk'], ['count', 'int']]),
  table('payments', 285, 664, [['id', 'uuid', 'pk'], ['order_id', 'uuid', 'fk'], ['state', 'text']]),
  table('products', 540, 664, [['id', 'uuid', 'pk'], ['name', 'text'], ['price', 'int']]),
  { id: 'note', kind: 'note', text: 'Keep old orders when a customer leaves.', x: 30, y: 672, w: 200, h: 92 },
]
const EDGES: Edge[] = [
  { from: 'cart', to: 'address', sides: ['r', 'l'] },
  { from: 'address', to: 'pay', sides: ['r', 'l'] },
  { from: 'pay', to: 'paid', sides: ['r', 'l'] },
  { from: 'paid', to: 'receipt', sides: ['r', 'l'], label: 'yes' },
  { from: 'receipt', to: 'pack', sides: ['r', 'l'] },
  { from: 'paid', to: 'retry', sides: ['b', 'l'], label: 'no' },
  { from: 'retry', to: 'pay', sides: ['b', 'b'], bend: 62 },
  { from: 'customers', to: 'orders', sides: ['r', 'l'], ends: ['one', 'many'] },
  { from: 'orders', to: 'order_items', sides: ['r', 'l'], ends: ['one', 'many'] },
  { from: 'products', to: 'order_items', sides: ['t', 'b'], ends: ['one', 'many'] },
  { from: 'orders', to: 'payments', sides: ['b', 't'], ends: ['one', 'one'] },
]

const byId = (list: Node[]) => Object.fromEntries(list.map((node) => [node.id, node]))

function mermaid(tables: boolean) {
  const nodes = byId(NODES)
  if (tables) {
    const relations = EDGES.filter((e) => e.ends).map((e) => `  ${e.from} ||--${e.ends![1] === 'many' ? 'o{' : '||'} ${e.to} : has`)
    const entities = NODES.flatMap((n) =>
      n.kind === 'table' ? [`  ${n.id} {`, ...n.rows.map(([name, type, key]) => `    ${type} ${name}${key ? ` ${key.toUpperCase()}` : ''}`), '  }'] : [],
    )
    return ['erDiagram', ...relations, ...entities].join('\n')
  }
  const drawn = (id: string) => {
    const { kind, text } = nodes[id]
    return id + (kind === 'choice' ? `{${text}}` : kind === 'start' ? `([${text}])` : `[${text}]`)
  }
  return ['flowchart LR', ...EDGES.filter((e) => !e.ends).map((e) => `  ${drawn(e.from)} -->${e.label ? `|${e.label}|` : ''} ${drawn(e.to)}`)].join('\n')
}

const OUT = { t: [0, -1], r: [1, 0], b: [0, 1], l: [-1, 0] } as const
const port = (box: Box, side: Side) => [box.x + (box.w * (1 + OUT[side][0])) / 2, box.y + (box.h * (1 + OUT[side][1])) / 2]

function route(a: Box, b: Box, { sides: [out, into], bend: set }: Edge) {
  const [x1, y1] = port(a, out)
  const [x2, y2] = port(b, into)
  const bend = set ?? Math.max(32, Math.hypot(x2 - x1, y2 - y1) * 0.42)
  const d = `M${x1} ${y1}C${x1 + OUT[out][0] * bend} ${y1 + OUT[out][1] * bend} ${x2 + OUT[into][0] * bend} ${y2 + OUT[into][1] * bend} ${x2} ${y2}`
  // The curve's own middle, for the label.
  const middle = [0, 1].map((n) => ([x1, y1][n] + [x2, y2][n]) / 2 + ((OUT[out][n] + OUT[into][n]) * bend * 3) / 8)
  return { d, middle }
}

const VIEWS = [
  { name: 'Canvas', room: { x: 0, y: 0, w: 1180, h: 810 }, least: 0.5, walk: ['paid', 'orders', 'pack', 'products', 'cart'] },
  { name: 'Flow diagram', room: FLOW, least: 0.62, walk: ['cart', 'address', 'pay', 'paid', 'receipt', 'pack'] },
  { name: 'ER diagram', room: TABLES, least: 0.62, walk: ['customers', 'orders', 'order_items', 'products', 'payments'] },
]
type Camera = { x: number; y: number; s: number }

function fit(width: number, height: number, { room, least }: (typeof VIEWS)[number]): Camera {
  const edge = width < 700 ? 18 : 28
  const s = Math.max(least, Math.min((width - edge * 2) / room.w, (height - edge * 2) / room.h, 1.3))
  const wide = room.w * s > width - edge * 2
  return { s, x: (wide ? edge : (width - room.w * s) / 2) - room.x * s, y: (height - room.h * s) / 2 - room.y * s }
}

// A canvas to try: the tabs move the view over one page, nodes drag and their
// arrows follow, and an agent walks along what is in view.
export function CanvasStage() {
  const [view, setView] = useState(0)
  const [nodes, setNodes] = useState(NODES)
  const [moved, setMoved] = useState<Camera | null>(null)
  const [held, setHeld] = useState<string | null>(null)
  const [step, setStep] = useState(0)
  const [copied, setCopied] = useState(false)
  const [room, width] = useWidth()
  const [stage, seen] = useInView<HTMLDivElement>(0.3)
  const [drawn, setDrawn] = useState(REDUCED)
  const last = useRef([0, 0])
  const going = useRef(0)
  const tabs = useTabPill(view)

  if (seen && !drawn) setDrawn(true)
  const height = width < 700 ? 460 : 700
  const camera = moved ?? fit(width || 1240, height, VIEWS[view])
  const box = byId(nodes)
  const walk = VIEWS[view].walk
  const at = box[walk[step % walk.length]]

  useEffect(() => {
    if (!seen || held || REDUCED) return
    const timer = setInterval(() => setStep((n) => n + 1), 2200)
    return () => clearInterval(timer)
  }, [seen, held, view])

  // Everything glides back to where it was, the arrows with it.
  const reset = () => {
    setMoved(null)
    cancelAnimationFrame(going.current)
    const from = byId(nodes)
    const start = performance.now()
    const tick = () => {
      const t = REDUCED ? 1 : Math.min(1, (performance.now() - start) / 450)
      const left = (1 - t) ** 3
      setNodes(NODES.map((n) => ({ ...n, x: n.x + (from[n.id].x - n.x) * left, y: n.y + (from[n.id].y - n.y) * left })))
      if (t < 1) going.current = requestAnimationFrame(tick)
    }
    tick()
  }

  // A mouse or pen moves nodes; a finger only moves the page.
  const down = (e: PointerEvent<HTMLDivElement>) => {
    if (e.button || (e.target as Element).closest('button')) return
    const node = e.pointerType === 'touch' ? null : (e.target as Element).closest<HTMLElement>('[data-node]')
    cancelAnimationFrame(going.current)
    e.currentTarget.setPointerCapture(e.pointerId)
    last.current = [e.clientX, e.clientY]
    setHeld(node?.dataset.node ?? 'page')
  }
  const move = (e: PointerEvent) => {
    if (!held) return
    const [dx, dy] = [e.clientX - last.current[0], e.clientY - last.current[1]]
    last.current = [e.clientX, e.clientY]
    if (held === 'page') setMoved((from) => ({ ...(from ?? camera), x: (from ?? camera).x + dx, y: (from ?? camera).y + (e.pointerType === 'touch' ? 0 : dy) }))
    else setNodes((all) => all.map((n) => (n.id === held ? { ...n, x: n.x + dx / camera.s, y: n.y + dy / camera.s } : n)))
  }
  const zoom = (by: number) => {
    const s = Math.min(2, Math.max(0.3, camera.s * by))
    const k = s / camera.s
    setMoved({ s, x: width / 2 - (width / 2 - camera.x) * k, y: height / 2 - (height / 2 - camera.y) * k })
  }

  return (
    <>
      <div ref={tabs} className="look-tabs pill-tabs" role="tablist" aria-label="What the canvas shows">
        {VIEWS.map(({ name }, i) => (
          <button key={name} type="button" role="tab" aria-selected={view === i} onClick={() => (setView(i), setMoved(null), setStep(0))}>
            {name}
          </button>
        ))}
      </div>
      <div ref={room} className="slab">
        <div
          ref={stage}
          className="cv"
          role="tabpanel"
          aria-label={VIEWS[view].name}
          data-drawn={drawn || undefined}
          data-held={held ?? undefined}
          style={{ height, '--x': `${camera.x}px`, '--y': `${camera.y}px`, '--s': camera.s } as CSSProperties}
          onPointerDown={down}
          onPointerMove={move}
          onPointerUp={() => setHeld(null)}
          onPointerCancel={() => setHeld(null)}
        >
          <div className="cv-page">
            {[
              { at: FLOW, name: 'Checkout', kind: 'Flow' },
              { at: TABLES, name: 'Orders', kind: 'ER, 5 tables' },
              { at: SCREEN, name: 'Checkout, one page', kind: 'Prototype, version 2' },
            ].map(({ at: { x, y, w, h }, name, kind }) => (
              <div key={name} className="cv-frame" style={{ left: x, top: y, width: w, height: h }}>
                <span>
                  <b>{name}</b> {kind}
                </span>
              </div>
            ))}

            <svg className="cv-lines" width="1180" height="810" aria-hidden>
              <defs>
                <marker id="cv-arrow" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="9" markerHeight="9" orient="auto">
                  <path d="M1 1L9 5L1 9" />
                </marker>
                <marker id="cv-one" viewBox="0 0 14 14" refX="0" refY="7" markerWidth="14" markerHeight="14" orient="auto-start-reverse">
                  <path d="M-8 2V12" />
                </marker>
                <marker id="cv-many" viewBox="0 0 14 14" refX="14" refY="7" markerWidth="14" markerHeight="14" orient="auto">
                  <path d="M14 1L2 7L14 13" />
                </marker>
              </defs>
              {EDGES.map((edge, i) => {
                const { from, to, label, ends } = edge
                const { d, middle } = route(box[from], box[to], edge)
                return (
                  <g key={from + to} style={{ '--i': i } as CSSProperties} data-near={from === at.id || to === at.id || undefined}>
                    <path
                      d={d}
                      markerStart={ends && 'url(#cv-one)'}
                      markerEnd={!ends ? 'url(#cv-arrow)' : ends[1] === 'many' ? 'url(#cv-many)' : 'url(#cv-one)'}
                    />
                    <path className="cv-pulse" d={d} pathLength="100" />
                    {label && (
                      <text x={middle[0]} y={middle[1]} dy="0.35em">
                        {label}
                      </text>
                    )}
                  </g>
                )
              })}
            </svg>

            {nodes.map((node, i) => (
              <div
                key={node.id}
                data-node={node.id}
                data-at={at.id === node.id || undefined}
                data-lifted={held === node.id || undefined}
                className={`cv-node cv-${node.kind}`}
                style={{ left: node.x, top: node.y, width: node.w, height: node.h, '--i': i } as CSSProperties}
              >
                {node.kind === 'choice' && (
                  <svg viewBox="0 0 100 100" preserveAspectRatio="none" aria-hidden>
                    <path d="M50 1L99 50L50 99L1 50Z" />
                  </svg>
                )}
                <b>{node.text}</b>
                {node.kind === 'table' &&
                  node.rows.map(([name, type, key]) => (
                    <span key={name} data-key={key}>
                      {key ? <KeyRound size={11} /> : <i />}
                      {name} <em>{type}</em>
                    </span>
                  ))}
              </div>
            ))}

            <div className="cv-screen" style={{ left: SCREEN.x + 24, top: SCREEN.y + 24, width: SCREEN.w - 48, height: SCREEN.h - 48 }}>
              <div className="cv-cover" />
              <b>Your order</b>
              <span>
                Risograph print <em>$24</em>
              </span>
              <span>
                Postage <em>$4</em>
              </span>
              <strong>Pay $28</strong>
              <p>
                <MessageSquare size={13} /> Say the total on the button.
              </p>
            </div>

            <div className="lb-actor cv-actor" style={{ translate: `${at.x + at.w * 0.72}px ${at.y + Math.min(at.h, 74) * 0.7}px` }} aria-hidden>
              <svg width="18" height="20" viewBox="0 0 18 20">
                <path d="M2 1.5l13.5 6.2-5.8 2-2.4 5.9z" fill="var(--bone)" stroke="#111" strokeWidth="1.2" strokeLinejoin="round" />
              </svg>
              <b style={{ background: 'var(--bone)' }}>claude</b>
            </div>
          </div>

          <p className="cv-hint">Drag anything. The arrows follow.</p>
          <div className="cv-tools">
            {view > 0 && (
              <button
                type="button"
                onClick={() => copy(mermaid(view === 2)).then(() => (setCopied(true), setTimeout(() => setCopied(false), 1600)))}
              >
                {copied ? 'Copied' : 'Copy as Mermaid'}
              </button>
            )}
            <button type="button" aria-label="Zoom out" onClick={() => zoom(1 / 1.25)}>
              <Minus size={15} />
            </button>
            <button type="button" aria-label="Fit to the view" title="Fit" className="cv-level" onClick={() => setMoved(null)}>
              {Math.round(camera.s * 100)}%
            </button>
            <button type="button" aria-label="Zoom in" onClick={() => zoom(1.25)}>
              <Plus size={15} />
            </button>
            <button type="button" aria-label="Reset the layout" title="Reset the layout" onClick={reset}>
              <RotateCcw size={14} />
            </button>
          </div>
        </div>
      </div>
    </>
  )
}
