import { useEffect, useState, type CSSProperties } from 'react'
import { AgentTerminal } from '@/components/AgentTerminal'
import { Bento } from '@/components/Bento'
import { CommandPalette, type PaletteCommand } from '@/components/CommandPalette'
import { DitherWord } from '@/components/DitherWord'
import { DataStack } from '@/components/DataStack'
import { Lifecycle } from '@/components/Lifecycle'
import { LiveBoard } from '@/components/LiveBoard'
import { DesignLook, HomeLook, TaskLook } from '@/components/Looks'
import { Mark } from '@/components/Mark'
import { CanvasStage } from '@/components/CanvasStage'
import { ThemeStage } from '@/components/ThemeStage'
import { PROJECTS } from '@/lib/projects'
import { ViewsMorph } from '@/components/ViewsMorph'
import { Command, copy, Fit, useTabPill } from '@/components/bits'

const REPO = 'https://github.com/satyasootar/tavlane'
const LATEST = `${REPO}/releases/latest/download`
const MCP = 'claude mcp add tavlane -- tavlane mcp'
const LINUX =
  'curl -fsSL https://github.com/satyasootar/tavlane/releases/latest/download/Tavlane-linux-x86_64.tar.gz | tar -xz && Tavlane/install.sh'

// GitHub's own mark, as its Octicons draw it.
function GitHub({ size = 22 }: { size?: number }) {
  return (
    <svg width={size} height={size} viewBox="0 0 16 16" fill="currentColor" aria-hidden>
      <path d="M8 0c4.42 0 8 3.58 8 8a8.013 8.013 0 0 1-5.45 7.59c-.4.08-.55-.17-.55-.38 0-.27.01-1.13.01-2.2 0-.75-.25-1.23-.54-1.48 1.78-.2 3.65-.88 3.65-3.95 0-.88-.31-1.59-.82-2.15.08-.2.36-1.02-.08-2.12 0 0-.67-.22-2.2.82-.64-.18-1.32-.27-2-.27-.68 0-1.36.09-2 .27-1.53-1.03-2.2-.82-2.2-.82-.44 1.1-.16 1.92-.08 2.12-.51.56-.82 1.28-.82 2.15 0 3.06 1.86 3.75 3.64 3.95-.23.2-.44.55-.51 1.07-.46.21-1.61.55-2.33-.66-.15-.24-.6-.83-1.23-.82-.67.01-.27.38.01.53.34.19.73.9.82 1.13.16.45.68 1.31 2.69.94 0 .67.01 1.3.01 1.49 0 .21-.15.45-.55.38A7.995 7.995 0 0 1 0 8c0-4.42 3.58-8 8-8Z" />
    </svg>
  )
}

const LOOKS = [
  {
    title: 'Home',
    lead: 'Home says what to do now.',
    text: 'Across every project: what is late, due today, or waiting for your review, what comes next, and what changed since yesterday.',
    page: <HomeLook />,
  },
  {
    title: 'A task',
    lead: 'A task holds the whole job.',
    text: 'Markdown notes with checklists and code, its own How to test list, links, and history. Hand off copies all of it for an agent in one click.',
    page: <TaskLook />,
  },
  {
    title: 'Design',
    lead: 'Design it before you build it.',
    text: 'Draw a flow or a data model on a canvas, or let an agent add one from Mermaid text. Prototypes are small HTML pages you comment on and approve.',
    page: <DesignLook />,
  },
]

const go = (id: string) => document.getElementById(id)?.scrollIntoView({ behavior: 'smooth' })

export default function App() {
  // The page takes a project's theme, as the app does.
  const [project, setProject] = useState(0)
  const [colors, setColors] = useState(PROJECTS[0].colors)
  const pick = (i: number) => {
    setProject(i)
    setColors(PROJECTS[i].colors)
  }
  const [searching, setSearching] = useState(false)
  const [shown, setShown] = useState(0)
  const lookTabs = useTabPill(shown)
  const glass = colors.slice(0, 3) as [string, string, string]

  useEffect(() => {
    const root = document.documentElement.style
    root.setProperty('--t1', colors[0])
    root.setProperty('--t2', colors[1])
    root.setProperty('--t4', colors[2])
    root.setProperty('--t3', colors[3])
  }, [colors])

  useEffect(() => {
    const key = (e: KeyboardEvent) => {
      if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 'k') (e.preventDefault(), setSearching((open) => !open))
      if (e.altKey && ['1', '2', '3'].includes(e.key)) (e.preventDefault(), pick(Number(e.key) - 1))
    }
    addEventListener('keydown', key)
    return () => removeEventListener('keydown', key)
  }, [])

  const commands: PaletteCommand[] = [
    { name: 'Download for Windows', run: () => (location.href = `${LATEST}/Tavlane-Setup-x64.exe`) },
    { name: 'Copy the command that connects Claude Code', run: () => void copy(MCP) },
    { name: 'Go to Agents', run: () => go('agents') },
    { name: 'Go to Views', run: () => go('views') },
    { name: 'Go to A look around', run: () => go('look') },
    { name: 'Go to Canvas', run: () => go('canvas') },
    { name: 'Go to Your data', run: () => go('data') },
    { name: 'Go to Install', run: () => go('install') },
    ...PROJECTS.map((p, i) => ({ name: `Switch to ${p.name}`, hint: `Alt ${i + 1}`, run: () => pick(i) })),
    { name: 'Open the repository on GitHub', run: () => window.open(REPO, '_blank', 'noopener') },
  ]

  return (
    <>
      <header className="nav">
        <div className="wrap">
          <a className="brand" href="#top">
            <Mark /> Tavlane
          </a>
          <a className="nav-github" href={REPO} target="_blank" rel="noopener" aria-label="Tavlane on GitHub" title="GitHub">
            <GitHub />
          </a>
          <a className="btn btn-small" href="#install">
            Download
          </a>
        </div>
      </header>

      <main id="top">
        <section className="hero">
          <div className="wrap">
            <a className="pill" href={`${REPO}/releases/latest`} target="_blank" rel="noopener">
              <b>Open source</b> See the latest release
            </a>
            <h1>The project board you and your AI agents share.</h1>
            <p className="lede">
              A native app for one person and their agents. Your tasks, designs, and prototypes live in one file on
              your own computer. No account, no cloud, no seats.
            </p>
            <div className="actions">
              <a className="btn" href={`${LATEST}/Tavlane-Setup-x64.exe`}>
                Download for Windows
              </a>
              <a className="btn btn-quiet" href="#install">
                Linux and macOS
              </a>
            </div>
            <div className="hero-board">
              <LiveBoard project={project} pick={pick} colors={colors} paint={setColors} />
            </div>
          </div>
        </section>

        <section id="agents" className="wrap block">
          <div className="split">
            <h2>
              Agents work on the same board. <span>Claude, Codex, Cursor, or any MCP client can claim a task and finish it.</span>
            </h2>
            <div className="connect">
              <p>
                An agent claims a task before it starts, so two agents never take the same one, and every change
                is in the task's History with the name of who made it. Connect one with a line:
              </p>
              <Command text={MCP} />
              <Command text="codex mcp add tavlane -- tavlane mcp" />
              <p className="fine">
                Any other MCP client runs the command <code>tavlane</code> with the argument <code>mcp</code>.
              </p>
            </div>
          </div>
          <AgentTerminal />
        </section>

        <section id="views" className="wrap block">
          <h2>
            Five views of the same tasks. <span>Drag a card between lanes, a bar along the timeline, or a task onto a day.</span>
          </h2>
          <ViewsMorph />
        </section>

        <section id="look" className="wrap block">
          {/* All three stay on the page, one over the other, so they can cross-fade and nothing jumps. */}
          <div className="look-leads">
            {LOOKS.map((look, i) => (
              <h2 key={look.title} data-on={shown === i || undefined} inert={shown !== i}>
                {look.lead} <span>{look.text}</span>
              </h2>
            ))}
          </div>
          <div ref={lookTabs} className="look-tabs pill-tabs" role="tablist" aria-label="A look around">
            {LOOKS.map((look, i) => (
              <button key={look.title} type="button" role="tab" aria-selected={shown === i} onClick={() => setShown(i)}>
                {look.title}
              </button>
            ))}
          </div>
          <div className="look slab">
            {LOOKS.map((look, i) => (
              <div
                key={look.title}
                role="tabpanel"
                aria-label={look.title}
                data-on={shown === i || undefined}
                inert={shown !== i}
                style={{ '--side': Math.sign(i - shown) } as CSSProperties}
              >
                <Fit width={960}>{look.page}</Fit>
              </div>
            ))}
          </div>
        </section>

        <section id="canvas" className="wrap block">
          <h2>
            One canvas for the whole idea.{' '}
            <span>Flows, data models, and prototypes lie side by side. Draw them, or let an agent add them from Mermaid text.</span>
          </h2>
          <CanvasStage />
        </section>

        <section className="wrap block">
          <ThemeStage themes={PROJECTS} colors={colors} change={setColors} />
        </section>

        <section className="wrap block">
          <h2>
            From a thought to done. <span>You write a task, an agent does the work, and you approve it. This is one ticket's whole life.</span>
          </h2>
          <Lifecycle />
        </section>

        <section className="wrap block">
          <h2>
            The parts you use every day. <span>Check an agent's work, bring in an old backlog, see what got done, and pass a task on.</span>
          </h2>
          <Bento />
        </section>

        <section id="data" className="wrap block">
          <DataStack />
        </section>

        <section id="install" className="wrap block">
          <h2>
            Install Tavlane. <span>Three native apps share one Rust core and one file format.</span>
          </h2>
          <div className="install">
            <article>
              <h3>Windows</h3>
              <p>Windows 10 version 2004 or later, x64 or ARM64. It installs for you alone and needs no administrator rights.</p>
              <div className="actions">
                <a className="btn btn-small" href={`${LATEST}/Tavlane-Setup-x64.exe`}>
                  Download the x64 installer
                </a>
                <a className="btn btn-quiet btn-small" href={`${LATEST}/Tavlane-Setup-arm64.exe`}>
                  ARM64
                </a>
              </div>
              <p className="fine">
                The installer isn't signed yet, so Windows may warn the first time: choose More info, then Run
                anyway. There is a <a href={`${LATEST}/Tavlane-windows-x64.zip`}>zip</a> too.
              </p>
            </article>
            <article>
              <h3>macOS</h3>
              <p>macOS 15 or later. There is no download yet, so build it from the source.</p>
              <a className="btn btn-quiet btn-small" href={`${REPO}#build-from-source`} target="_blank" rel="noopener">
                Read how to build it
              </a>
            </article>
            <article className="install-wide">
              <h3>Linux</h3>
              <p>Ubuntu 24.04 or later, with GTK 4.12 or later.</p>
              <Command text={LINUX} line />
            </article>
          </div>
        </section>
      </main>

      <footer className="foot">
        <div className="wrap foot-cols">
          <div>
            <a className="brand" href="#top">
              <Mark /> Tavlane
            </a>
            <p>A native project manager for one person and their AI agents. Free and open source.</p>
          </div>
          <nav aria-label="On this page">
            <h3>On this page</h3>
            <a href="#agents">Agents</a>
            <a href="#views">Views</a>
            <a href="#look">A look around</a>
            <a href="#data">Your data</a>
            <a href="#install">Install</a>
          </nav>
          <nav aria-label="Project">
            <h3>Project</h3>
            <a href={REPO} target="_blank" rel="noopener">
              <GitHub size={16} /> GitHub
            </a>
            <a href={`${REPO}/releases`} target="_blank" rel="noopener">Releases</a>
            <a href={`${REPO}/issues`} target="_blank" rel="noopener">Issues</a>
            <a href={`${REPO}/blob/main/LICENSE`} target="_blank" rel="noopener">MIT License</a>
          </nav>
          <nav aria-label="Guides">
            <h3>Guides</h3>
            <a href={`${REPO}/blob/main/AGENTS.md`} target="_blank" rel="noopener">Guide for agents</a>
            <a href={`${REPO}/blob/main/CONNECTORS.md`} target="_blank" rel="noopener">Writing a connector</a>
            <a href={`${REPO}#shortcuts`} target="_blank" rel="noopener">Shortcuts</a>
            <a href={`${REPO}#build-from-source`} target="_blank" rel="noopener">Build from source</a>
          </nav>
        </div>
        <DitherWord className="foot-word" text="TAVLANE" colors={glass} />
      </footer>

      <CommandPalette open={searching} onOpenChange={setSearching} commands={commands} />
    </>
  )
}
