import { useEffect, useState, type CSSProperties } from 'react'
import { AgentTerminal } from '@/components/AgentTerminal'
import { Bento } from '@/components/Bento'
import { CommandPalette, type PaletteCommand } from '@/components/CommandPalette'
import { DitherWord } from '@/components/DitherWord'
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
const MAC_DMG = `${LATEST}/Tavlane.dmg`
const MCP = 'claude mcp add tavlane -- tavlane mcp'
const APT = 'https://satyasootar.github.io/tavlane'
// apt finds Tavlane only after the first two lines, so Copy gives all of them.
const LINUX = `sudo curl -fsSLo /usr/share/keyrings/tavlane.asc ${APT}/tavlane.asc &&
sudo curl -fsSLo /etc/apt/sources.list.d/tavlane.sources ${APT}/tavlane.sources &&
sudo apt update && sudo apt install tavlane`

// The brands' own marks, on a grid of 16.
const GITHUB =
  'M8 0c4.42 0 8 3.58 8 8a8.013 8.013 0 0 1-5.45 7.59c-.4.08-.55-.17-.55-.38 0-.27.01-1.13.01-2.2 0-.75-.25-1.23-.54-1.48 1.78-.2 3.65-.88 3.65-3.95 0-.88-.31-1.59-.82-2.15.08-.2.36-1.02-.08-2.12 0 0-.67-.22-2.2.82-.64-.18-1.32-.27-2-.27-.68 0-1.36.09-2 .27-1.53-1.03-2.2-.82-2.2-.82-.44 1.1-.16 1.92-.08 2.12-.51.56-.82 1.28-.82 2.15 0 3.06 1.86 3.75 3.64 3.95-.23.2-.44.55-.51 1.07-.46.21-1.61.55-2.33-.66-.15-.24-.6-.83-1.23-.82-.67.01-.27.38.01.53.34.19.73.9.82 1.13.16.45.68 1.31 2.69.94 0 .67.01 1.3.01 1.49 0 .21-.15.45-.55.38A7.995 7.995 0 0 1 0 8c0-4.42 3.58-8 8-8Z'
const INSTAGRAM =
  'M8 0C5.829 0 5.556.01 4.703.048 3.85.088 3.269.222 2.76.42a3.9 3.9 0 0 0-1.417.923A3.9 3.9 0 0 0 .42 2.76C.222 3.268.087 3.85.048 4.7.01 5.555 0 5.827 0 8.001c0 2.172.01 2.444.048 3.297.04.852.174 1.433.372 1.942.205.526.478.972.923 1.417.444.445.89.719 1.416.923.51.198 1.09.333 1.942.372C5.555 15.99 5.827 16 8 16s2.444-.01 3.298-.048c.851-.04 1.434-.174 1.943-.372a3.9 3.9 0 0 0 1.416-.923c.445-.445.718-.891.923-1.417.197-.509.332-1.09.372-1.942C15.99 10.445 16 10.173 16 8s-.01-2.445-.048-3.299c-.04-.851-.175-1.433-.372-1.941a3.9 3.9 0 0 0-.923-1.417A3.9 3.9 0 0 0 13.24.42c-.51-.198-1.092-.333-1.943-.372C10.443.01 10.172 0 7.998 0zm-.717 1.442h.718c2.136 0 2.389.007 3.232.046.78.035 1.204.166 1.486.275.373.145.64.319.92.599s.453.546.598.92c.11.281.24.705.275 1.485.039.843.047 1.096.047 3.231s-.008 2.389-.047 3.232c-.035.78-.166 1.203-.275 1.485a2.5 2.5 0 0 1-.599.919c-.28.28-.546.453-.92.598-.28.11-.704.24-1.485.276-.843.038-1.096.047-3.232.047s-2.39-.009-3.233-.047c-.78-.036-1.203-.166-1.485-.276a2.5 2.5 0 0 1-.92-.598 2.5 2.5 0 0 1-.6-.92c-.109-.281-.24-.705-.275-1.485-.038-.843-.046-1.096-.046-3.233s.008-2.388.046-3.231c.036-.78.166-1.204.276-1.486.145-.373.319-.64.599-.92s.546-.453.92-.598c.282-.11.705-.24 1.485-.276.738-.034 1.024-.044 2.515-.045zm4.988 1.328a.96.96 0 1 0 0 1.92.96.96 0 0 0 0-1.92m-4.27 1.122a4.109 4.109 0 1 0 0 8.217 4.109 4.109 0 0 0 0-8.217m0 1.441a2.667 2.667 0 1 1 0 5.334 2.667 2.667 0 0 1 0-5.334'
const X =
  'M12.6.75h2.454l-5.36 6.142L16 15.25h-4.937l-3.867-5.07-4.425 5.07H.316l5.733-6.57L0 .75h5.063l3.495 4.633L12.601.75Zm-.86 13.028h1.36L4.323 2.145H2.865z'
const LINKEDIN =
  'M0 1.146C0 .513.526 0 1.175 0h13.65C15.474 0 16 .513 16 1.146v13.708c0 .633-.526 1.146-1.175 1.146H1.175C.526 16 0 15.487 0 14.854zm4.943 12.248V6.169H2.542v7.225zm-1.2-8.212c.837 0 1.358-.554 1.358-1.248-.015-.709-.52-1.248-1.342-1.248S2.4 3.226 2.4 3.934c0 .694.521 1.248 1.327 1.248zm4.908 8.212V9.359c0-.216.016-.432.08-.586.173-.431.568-.878 1.232-.878.869 0 1.216.662 1.216 1.634v3.865h2.401V9.25c0-2.22-1.184-3.252-2.764-3.252-1.274 0-1.845.7-2.165 1.193v.025h-.016l.016-.025V6.169h-2.4c.03.678 0 7.225 0 7.225z'

const Logo = ({ path, size = 20 }: { path: string; size?: number }) => (
  <svg width={size} height={size} viewBox="0 0 16 16" fill="currentColor" aria-hidden>
    <path d={path} />
  </svg>
)

// Under the footer's brand. One without an address is drawn, and is no link yet.
const SOCIAL: [name: string, path: string, url: string][] = [
  ['GitHub', GITHUB, REPO],
  ['Instagram', INSTAGRAM, 'https://www.instagram.com/satyasootar'],
  ['X', X, 'https://x.com/satyasootar'],
  ['LinkedIn', LINKEDIN, 'https://www.linkedin.com/in/satyaprangyasootar/'],
]

const LOOKS = [
  {
    title: 'Home',
    lead: 'Home says what to do now.',
    text: 'Across every project.',
    page: <HomeLook />,
  },
  {
    title: 'A task',
    lead: 'A task holds the whole job.',
    text: 'Notes, steps, and tests.',
    page: <TaskLook />,
  },
  {
    title: 'Design',
    lead: 'Design it before you build it.',
    text: 'Flows and prototypes.',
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
    { name: 'Download for Mac (M-series, macOS 15+)', run: () => (location.href = MAC_DMG) },
    { name: 'Copy the command that connects Claude Code', run: () => void copy(MCP) },
    { name: 'Go to Agents', run: () => go('agents') },
    { name: 'Go to Views', run: () => go('views') },
    { name: 'Go to A look around', run: () => go('look') },
    { name: 'Go to Canvas', run: () => go('canvas') },
    { name: 'Go to Install', run: () => go('install') },
    { name: 'Open the docs', run: () => (location.href = './docs.html') },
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
          <a className="nav-docs" href="./docs.html">
            Docs
          </a>
          <a className="nav-github" href={REPO} target="_blank" rel="noopener" aria-label="Tavlane on GitHub" title="GitHub">
            <Logo path={GITHUB} size={22} />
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
              Your tasks, designs, and prototypes in one native app.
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
              Agents work on the same board. <span>Claude, Codex, or any MCP client.</span>
            </h2>
            <div className="connect">
              <Command text={MCP} />
              <Command text="codex mcp add tavlane -- tavlane mcp" />
            </div>
          </div>
          <AgentTerminal />
        </section>

        <section id="views" className="wrap block">
          <h2>
            Five views of the same tasks. <span>Drag anything.</span>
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
            One canvas for the whole idea. <span>Drawn by you or an agent.</span>
          </h2>
          <CanvasStage />
        </section>

        <section className="wrap block">
          <h2>
            A theme for every project. <span>Pick one, or drag a color.</span>
          </h2>
          <ThemeStage project={project} pick={pick} colors={colors} change={setColors} />
        </section>

        <section className="wrap block">
          <h2>The parts you use every day.</h2>
          <Bento />
        </section>

        <section id="install" className="wrap block">
          <h2>
            Install Tavlane. <span>Free and open source.</span>
          </h2>
          <div className="install">
            <article>
              <h3>Windows</h3>
              <p>Windows 10 or later</p>
              <div className="actions">
                <a className="btn btn-small" href={`${LATEST}/Tavlane-Setup-x64.exe`}>
                  Download
                </a>
                <a className="btn btn-quiet btn-small" href={`${LATEST}/Tavlane-Setup-arm64.exe`}>
                  ARM64
                </a>
              </div>
            </article>
            <article>
              <h3>Linux</h3>
              <p>Ubuntu 24.04 or later</p>
              <Command text="sudo apt install tavlane" copies={LINUX} line />
            </article>
            <article>
              <h3>macOS</h3>
              <p>M-series Macs<br />macOS 15 or later</p>
              <div className="actions">
                <a className="btn btn-small" href={MAC_DMG}>
                  Download DMG
                </a>
                <a className="btn btn-quiet btn-small" href="./docs.html#macos">
                  Install guide
                </a>
              </div>
            </article>
          </div>
          <p className="fine">
            Windows may warn you the first time. <a href="./docs.html#windows">Here is why</a>
            <br />
            On Linux, Copy includes a one-time setup. <a href="./docs.html#linux-other">Not on Ubuntu or Debian?</a>
            <br />
            Apple hasn’t notarized Tavlane. <a href="./docs.html#macos">What to do if macOS blocks it</a>
          </p>
        </section>
      </main>

      <footer className="foot">
        <div className="wrap foot-cols">
          <div>
            <a className="brand" href="#top">
              <Mark /> Tavlane
            </a>
            <p>The project board you and your AI agents share.</p>
            <div className="foot-social">
              {SOCIAL.map(([name, path, url]) =>
                url ? (
                  <a key={name} href={url} target="_blank" rel="noopener" aria-label={`Tavlane on ${name}`} title={name}>
                    <Logo path={path} />
                  </a>
                ) : (
                  <span key={name} title={name}>
                    <Logo path={path} />
                  </span>
                ),
              )}
            </div>
          </div>
          <nav aria-label="On this page">
            <h3>On this page</h3>
            <a href="#agents">Agents</a>
            <a href="#views">Views</a>
            <a href="#look">A look around</a>
            <a href="#install">Install</a>
          </nav>
          <nav aria-label="Project">
            <h3>Project</h3>
            <a href={`${REPO}/releases`} target="_blank" rel="noopener">Releases</a>
            <a href={`${REPO}/issues`} target="_blank" rel="noopener">Issues</a>
            <a href={`${REPO}/blob/main/LICENSE`} target="_blank" rel="noopener">MIT License</a>
            <a href="./privacy.html">Privacy</a>
          </nav>
          <nav aria-label="Guides">
            <h3>Guides</h3>
            <a href="./docs.html">Docs</a>
            <a href={`${REPO}/blob/main/AGENTS.md`} target="_blank" rel="noopener">Guide for agents</a>
            <a href={`${REPO}/blob/main/CONNECTORS.md`} target="_blank" rel="noopener">Writing a connector</a>
            <a href="./docs.html#shortcuts">Shortcuts</a>
            <a href={`${REPO}#build-from-source`} target="_blank" rel="noopener">Build from source</a>
          </nav>
        </div>
        <DitherWord className="foot-word" text="TAVLANE" colors={glass} />
      </footer>

      <CommandPalette open={searching} onOpenChange={setSearching} commands={commands} />
    </>
  )
}
