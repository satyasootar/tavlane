# [![Tavlane: the project board you and your AI agents share](assets/readme/banner.webp)](https://github.com/satyasootar/tavlane/releases/latest)

<p align="center">
  <b>A native project manager for one person and their AI agents.</b><br>
  Your tasks, designs, and prototypes in one file on your own computer. No account, no cloud, no seats.
</p>

<p align="center">
  <a href="https://github.com/satyasootar/tavlane/releases/latest"><img alt="Latest release" src="https://img.shields.io/github/v/release/satyasootar/tavlane?label=release&color=2C5BDB"></a>
  <a href="#install"><img alt="Windows, Linux, macOS" src="https://img.shields.io/badge/platform-Windows_%7C_Linux_%7C_macOS-1c1c2a"></a>
  <a href="#use-it-with-your-agents"><img alt="MCP server built in" src="https://img.shields.io/badge/MCP-built_in-8CABFF"></a>
  <a href="LICENSE"><img alt="MIT License" src="https://img.shields.io/badge/license-MIT-1c1c2a"></a>
</p>

<p align="center">
  <a href="#install">Install</a> ·
  <a href="#what-its-for">What it's for</a> ·
  <a href="#a-look-around">A look around</a> ·
  <a href="#use-it-with-your-agents">Agents &amp; MCP</a> ·
  <a href="#shortcuts">Shortcuts</a> ·
  <a href="#build-from-source">Build from source</a>
</p>

<p align="center"><img src="assets/readme/hero.webp" alt="Tavlane in dark mode: a Kanban board with the task panel open, two cards held by Claude and Codex." width="920"></p>

## Install

**Windows** (10 version 2004 or later, x64 or ARM64)

Download [Tavlane-Setup-x64.exe](https://github.com/satyasootar/tavlane/releases/latest/download/Tavlane-Setup-x64.exe)
(or [ARM64](https://github.com/satyasootar/tavlane/releases/latest/download/Tavlane-Setup-arm64.exe)) and run it.
It installs for you alone, needs no administrator rights, and adds Tavlane to the Start menu. The installer
isn't signed yet, so Windows may warn the first time: choose More info, then Run anyway.

Or take the [zip](https://github.com/satyasootar/tavlane/releases/latest/download/Tavlane-windows-x64.zip)
([ARM64](https://github.com/satyasootar/tavlane/releases/latest/download/Tavlane-windows-arm64.zip)), unzip it
anywhere, and run `Tavlane.exe`. Either way there is nothing else to install: the runtimes are inside.

**Ubuntu and Debian** (Ubuntu 24.04 or later, Debian 13 or later)

```sh
sudo curl -fsSLo /usr/share/keyrings/tavlane.asc https://satyasootar.github.io/tavlane/tavlane.asc
sudo curl -fsSLo /etc/apt/sources.list.d/tavlane.sources https://satyasootar.github.io/tavlane/tavlane.sources
sudo apt update && sudo apt install tavlane
```

**Other Linux systems** (GTK 4.12 or later)

```sh
curl -fsSL https://github.com/satyasootar/tavlane/releases/latest/download/Tavlane-linux-x86_64.tar.gz | tar -xz && Tavlane/install.sh
```

Prototypes are small web pages: to open them inside the app this way, install WebKitGTK 6.0 from your system's
packages. apt brings it along. Everything else works without it.

**macOS** (M-series Macs only, macOS 15 or later)

1. Download [**Tavlane.dmg**](https://github.com/satyasootar/tavlane/releases/latest/download/Tavlane.dmg) and double-click it.
2. In the window that opens, drag **Tavlane** into the **Applications** folder.
3. Open **Tavlane** from **Applications**. If it opens, you're done.
4. Apple hasn't notarized this build, so macOS may show this warning on first launch.

   > Apple could not verify “Tavlane” is free of malware that may harm your Mac or compromise your privacy.

   Follow [Apple's steps](https://support.apple.com/en-us/102445) below **only if you trust the download and have verified its source**.
   If macOS says the app is damaged or contains malware, stop.

5. Open **System Settings → Privacy & Security**.
6. Scroll down to the message about Tavlane and click **Open Anyway**.
7. Confirm if prompted, then click **Open** to launch Tavlane.

<details>
<summary>How to verify the download (SHA-256)</summary>

Save [Tavlane.dmg.sha256](https://github.com/satyasootar/tavlane/releases/latest/download/Tavlane.dmg.sha256)
and `Tavlane.dmg` from the same GitHub release in your **Downloads** folder. Open **Terminal** and run

```sh
cd ~/Downloads && shasum -a 256 -c Tavlane.dmg.sha256
```

You should see `Tavlane.dmg: OK`. If the check fails, don't open the app.

</details>

Tavlane updates itself from this repository's releases, after asking (an apt install updates with apt). The [docs](https://tavlaneapp.vercel.app/docs) go from
installing it to a connected AI agent. Want to look around first?
Import `samples/sample-data.json` (app menu › File › Import…).

## What it's for

- **Planning your own work.** Board, List, Table, Calendar, and Timeline over the same tasks, with modules, labels, priorities, and dates.
- **Working with AI agents.** Claude, Codex, Cursor, or any MCP client can read the board, claim a task, and finish it. Cards show who holds what.
- **Handing work off.** One click copies everything an agent needs for a task: the checklist, how to test it, the project brief, and the linked designs.
- **Designing before building.** Diagrams on a canvas, and clickable HTML prototypes you comment on and approve.
- **Keeping it yours.** One SQLite file, a daily JSON backup, export and import whenever you like.

## A look around

### Five views of the same tasks

<p align="center"><img src="assets/readme/views.webp" alt="The List, Timeline, and Calendar views of one project, side by side." width="920"></p>

Drag a card between lanes, a bar along the timeline, or a task onto a day. Type in a table cell, or paste a
block of cells from a spreadsheet. Every view shares one filter bar.

### Agents work on the same board

<p align="center"><img src="assets/readme/agents.webp" alt="Close-up: two cards that say claude is working and codex is working, and the Hand off popover with its word counts." width="920"></p>

An agent claims a task before it starts, so two agents never take the same one. The card says who is
working, Home says what each agent finished and what waits for you, and every change is in the task's History
with the name of who made it.

### Home: what to do now

<p align="center"><img src="assets/readme/home.webp" alt="Home: what agents are working on, what is due today, what comes next, and what changed since yesterday." width="920"></p>

Across every project: what is late, due today, or waiting for your review, what comes next, and what
changed since yesterday.

### A task, in full

<p align="center"><img src="assets/readme/task.webp" alt="A task as a full page and as a side panel: Markdown notes with a checklist and code, How to test, links, and activity." width="920"></p>

Notes are Markdown, formatted as you type: headings, checklists, code with syntax colors, and pictures
pasted between the lines. Every task has its own **How to test** checklist, links to other tasks, and a history
you can restore from.

### Design: diagrams and prototypes

<p align="center"><img src="assets/readme/design.webp" alt="A design page with a flowchart and an ER diagram, and a clickable prototype open in the viewer." width="920"></p>

Draw a flow or a data model on a canvas, or let an agent add one from Mermaid text. Prototypes are small
HTML pages an agent writes: click through them, pin comments on any element, tune the spacing and colors,
and approve the version to build.

### Keyboard first

<p align="center"><img src="assets/readme/keys.webp" alt="Close-up: the Ctrl K search and the New task window reading #Blog !high friday from the title." width="920"></p>

`Ctrl K` finds tasks, designs, projects, and settings, and runs any command. In a new task's title,
`#Blog !high friday` sets the module, the priority, and the due date.

### A theme for every project

<p align="center"><img src="assets/readme/theme.webp" alt="The project theme editor beside a project's Overview." width="920"></p>

Up to three colors, a light or dark sidebar, strength, and grain, so you always know which project you
are in. The app itself is light, dark, or follows the system.

## Use it with your agents

The `tavlane` command and its MCP server are part of the app. They follow the same rules as the window,
and the window shows every change within a second.

| Works with | Run |
| --- | --- |
| **Claude Code** | `claude mcp add tavlane -- tavlane mcp` |
| **Codex** | `codex mcp add tavlane -- tavlane mcp` |
| **Any MCP client** | command `tavlane`, argument `mcp` |
| **A terminal or a script** | `tavlane help` |

On Windows the command is `bin\tavlane.exe` in the app's folder; Settings › Agents makes it available in
every terminal and tests the connection.

| Goal | Example |
| --- | --- |
| See the projects | `tavlane projects` |
| List open tasks | `tavlane tasks WEB --status todo` |
| Take the next task | `tavlane claim WEB --agent claude` |
| Add a task | `tavlane add WEB "Fix the footer links" --label Bug --priority high` |
| Add what you did | `tavlane edit WEB-12 --append-notes "Fixed in the footer component."` |
| Finish it | `tavlane done WEB-12` |
| Get everything an AI needs | `tavlane handoff WEB-12` |
| Add a diagram | `tavlane canvas-add WEB "Checkout flow" --mermaid @flow.mmd` |
| Search every project | `tavlane search "header bug"` |

Agents archive instead of delete, so nothing they do is lost. The full guide is [AGENTS.md](AGENTS.md),
and [CONNECTORS.md](CONNECTORS.md) explains how to write a connector to another tool.

<details>
<summary><b>Using WSL?</b></summary>

Run the Windows `tavlane.exe` from WSL instead of installing the Linux binary there:

```sh
claude mcp add tavlane -- /mnt/c/path/to/Tavlane/bin/tavlane.exe mcp
```

The Linux binary inside WSL keeps its own data under `~/.local/share/Tavlane/`, so its changes never
reach the Windows app, and SQLite's WAL mode is not safe across `/mnt/c`.

</details>

## Shortcuts

| Do this | Keys |
| --- | --- |
| Search and run commands | `Ctrl K` |
| New task | `Ctrl N` |
| Home | `Ctrl 0` |
| Switch project | `Alt 1` to `Alt 9` |
| Board, List, Table, Calendar, Timeline | `Ctrl Shift 1` to `5` |
| Open the task as a full page | `Ctrl O` |
| Move the task a lane | `Ctrl [` and `Ctrl ]` |
| Mark it done | `Ctrl Enter` |
| Hand off | `Ctrl Shift H` |
| Hide the sidebar | `Ctrl S` |
| Larger or smaller text | `Ctrl +` and `Ctrl -` |
| Settings | `Ctrl ,` |

The pictures and shortcuts here are the Windows app's; [FEATURE_PARITY.md](FEATURE_PARITY.md) says what
each platform has.

## Your data

| Platform | Data file |
| --- | --- |
| Windows | `%APPDATA%\Tavlane\Tavlane.sqlite`, or `%USERPROFILE%\Tavlane\Tavlane.sqlite` once the Microsoft Store version was installed |
| Linux | `~/.local/share/Tavlane/Tavlane.sqlite` |
| macOS | `~/Library/Application Support/Tavlane/Tavlane.sqlite` |

The format is the same on every platform. Export everything, or one project, as JSON; import it merged or
replacing; a JSON backup is written every day beside the data file. The app sends nothing anywhere unless
you set up a connector: by itself it only checks for a new release, which you can turn off.

## Build from source

Three native apps share one Rust core (`core/`): models, rules, SQLite, export and import, and the agent command.

| Platform | UI | Bridge to the core |
| --- | --- | --- |
| Windows | WinUI 3 in `windows/` (C#) | JSON C ABI (`core/src/ffi.rs`) |
| Linux | GTK 4 in `linux/` (Rust) | direct crate dependency |
| macOS | SwiftUI in `mac/` | UniFFI Swift bindings |

**Windows.** Rust, the .NET 8 SDK, and Visual Studio 2022 Build Tools with the Desktop development with C++
workload. From a Developer PowerShell at the repository root:

```powershell
Push-Location core; cargo build --release --locked --lib --bin tavlane; Pop-Location
Push-Location windows; dotnet publish src/Tavlane.App -c Release -r win-x64 -p:Platform=x64 -o ../dist/Tavlane-windows-x64; Pop-Location
& .\dist\Tavlane-windows-x64\Tavlane.exe
```

**Linux**

```sh
sudo apt install build-essential libgtk-4-dev   # and Rust: https://rustup.rs
git clone https://github.com/satyasootar/tavlane && cd tavlane
linux/install.sh
```

**macOS.** The Xcode Command Line Tools and Rust 1.91 or later; Xcode itself isn't needed.

```sh
git clone https://github.com/satyasootar/tavlane && cd tavlane
mac/build.sh --open
```

The second half of [AGENTS.md](AGENTS.md) is the map of the code and its rules, for people and agents
changing it.

## Contributing

Bugs, ideas, and pull requests are welcome: [CONTRIBUTING.md](CONTRIBUTING.md) says how, and the
[code of conduct](CODE_OF_CONDUCT.md) applies everywhere in the project. Report a security problem in private, as
[SECURITY.md](SECURITY.md) says.

## Privacy

The app has no account, no analytics, and no tracking. [PRIVACY.md](PRIVACY.md) says what is kept where, and when the app goes online.

## License

[MIT](LICENSE)

The Claude, OpenAI, Gemini, Antigravity, Cursor, OpenCode, and Mistral AI names and logos belong to their owners.
Tavlane uses them only to name the agent that did the work.
