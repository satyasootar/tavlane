import { Fragment, useEffect, useRef, type ReactNode } from 'react'
import { Menu } from '@base-ui/react/menu'
import { Check } from 'lucide-react'
import { laneOf, move, NAMES, TODAY, day, yours, type Board, type Task } from '@/lib/board'
import type { Project } from '@/lib/projects'
import type { Status } from './bits'
import { AgentIcon } from './AgentIcon'
import { Ring } from './bits'

export type Page = 'home' | 'overview' | 'tasks' | 'design' | 'modules' | 'settings' | 'archive'
// What every page of the window gets: the board, and what can be done from anywhere.
export type Desk = {
  project: Project
  board: Board
  change: (to: (board: Board) => Board) => void
  go: (page: Page, filter?: string) => void
  open: (id: string | null) => void
  compose: (lane?: Status, module?: string) => void
}

export const late = (task: Task) => task.due !== undefined && task.due < TODAY
export const dueText = (task: Task) => (task.due === undefined ? '' : task.due === TODAY ? 'Today' : day(task.due))
// What opens over the page takes the keyboard, and gives it back as it closes.
export function useKeyboard<T extends HTMLElement>() {
  const ref = useRef<T>(null)
  useEffect(() => {
    const before = document.activeElement as HTMLElement | null
    ref.current!.focus({ preventScroll: true })
    return () => before?.focus({ preventScroll: true })
  }, [])
  return ref
}
export const tone = (task: Task, done?: boolean) => (done ? '' : late(task) ? 'lb-late' : task.due === TODAY ? 'lb-today' : '')
export const steps = (board: Board, id: string) => [board.ticked[id]?.length ?? 0, board.tasks[id].steps.length] as const

export type Item = { name: string; icon?: ReactNode; on?: boolean; stay?: boolean; run: () => void } | null
// A button that opens a small menu; null is a line between items.
export function Pick({ items, label, className, children }: { items: Item[]; label?: string; className?: string; children: ReactNode }) {
  return (
    <Menu.Root modal={false}>
      <Menu.Trigger className={className} aria-label={label} title={label}>
        {children}
      </Menu.Trigger>
      <Menu.Portal>
        <Menu.Positioner className="pk-place" sideOffset={6} align="start" collisionPadding={10}>
          <Menu.Popup className="pk">
            {items.map((item, i) => (
              <Fragment key={item?.name ?? i}>
                {item ? (
                  <Menu.Item className="pk-item" closeOnClick={!item.stay} onClick={item.run}>
                    {item.icon}
                    <span>{item.name}</span>
                    {item.on && <Check size={14} />}
                  </Menu.Item>
                ) : (
                  <Menu.Separator className="pk-line" />
                )}
              </Fragment>
            ))}
          </Menu.Popup>
        </Menu.Positioner>
      </Menu.Portal>
    </Menu.Root>
  )
}

export function RingButton({ desk: { board, change }, id, size = 15 }: { desk: Desk; id: string; size?: number }) {
  const lane = laneOf(board, id) ?? 'todo'
  const done = lane === 'done'
  return (
    <button
      type="button"
      className="lb-ring"
      aria-label={done ? `Reopen ${id}` : `Finish ${id}`}
      title={done ? 'Reopen' : 'Finish'}
      onClick={() => change((now) => yours(move(now, 'you', id, done ? 'todo' : 'done'), id))}
    >
      <Ring status={lane} size={size} />
    </button>
  )
}

// A task as a line: the ring finishes it, the rest opens it.
export function Line({ desk, id, says }: { desk: Desk; id: string; says?: ReactNode }) {
  const { board, open } = desk
  const task = board.tasks[id]
  const holder = board.holder[id]
  return (
    <div className="lb-line" data-task={id} data-done={laneOf(board, id) === 'done' || undefined}>
      <RingButton desk={desk} id={id} />
      <button type="button" onClick={() => open(id)}>
        <small>{id}</small>
        <span>{task.title}</span>
        {says ??
          (holder ? (
            <em className="lb-works">
              <AgentIcon name={holder} size={13} /> {steps(board, id).join(' of ')}
            </em>
          ) : (
            laneOf(board, id) === 'review' ? <em>{NAMES.review}</em> : <em className={tone(task)}>{dueText(task)}</em>
          ))}
      </button>
    </div>
  )
}
