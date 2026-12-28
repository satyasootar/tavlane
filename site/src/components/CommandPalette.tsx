import { useEffect, useState } from 'react'
import { Dialog } from '@base-ui/react/dialog'

export type PaletteCommand = { name: string; hint?: string; run: () => void }

// The page's own Ctrl K: the app's search and command bar, for this site.
export function CommandPalette({
  open,
  onOpenChange,
  commands,
}: {
  open: boolean
  onOpenChange: (open: boolean) => void
  commands: PaletteCommand[]
}) {
  const [text, setText] = useState('')
  const [chosen, setChosen] = useState(0)
  const words = text.toLowerCase().split(/\s+/).filter(Boolean)
  const found = commands.filter((command) => words.every((word) => command.name.toLowerCase().includes(word)))

  useEffect(() => {
    if (open) (setText(''), setChosen(0))
  }, [open])

  const run = (command?: PaletteCommand) => {
    if (!command) return
    onOpenChange(false)
    command.run()
  }

  return (
    <Dialog.Root open={open} onOpenChange={onOpenChange}>
      <Dialog.Portal>
        <Dialog.Backdrop className="cp-backdrop" />
        <Dialog.Popup className="cp slab">
          <Dialog.Title className="sr-only">Search this page and run a command</Dialog.Title>
          <input
            autoFocus
            value={text}
            placeholder="Go to a section or run a command"
            aria-label="Search commands"
            onChange={(e) => (setText(e.target.value), setChosen(0))}
            onKeyDown={(e) => {
              if (e.key === 'ArrowDown') (e.preventDefault(), setChosen((chosen + 1) % Math.max(1, found.length)))
              if (e.key === 'ArrowUp') (e.preventDefault(), setChosen((chosen + found.length - 1) % Math.max(1, found.length)))
              if (e.key === 'Enter') run(found[chosen])
            }}
          />
          <ul>
            {found.map((command, i) => (
              <li key={command.name}>
                <button
                  type="button"
                  tabIndex={-1}
                  data-on={i === chosen || undefined}
                  onPointerMove={() => setChosen(i)}
                  onClick={() => run(command)}
                >
                  {command.name}
                  {command.hint && <kbd>{command.hint}</kbd>}
                </button>
              </li>
            ))}
            {!found.length && <li className="cp-none">Nothing here is called that.</li>}
          </ul>
        </Dialog.Popup>
      </Dialog.Portal>
    </Dialog.Root>
  )
}
