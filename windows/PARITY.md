# Tavlane for Windows: feature parity checklist

Audit of the macOS app (`mac/Sources/Tavlane`, 11k lines of SwiftUI/AppKit), the Rust core (`core/`), the
`tavlane` command and MCP server, and the build and release tooling. Every row is a behavior the
Windows app (`windows/`) must have. The right column names where it lives on Windows and how it is
checked: **R** a Rust test (`cargo test`), **C** a core test (`windows/tests/Tavlane.Core.Tests`, runs
the C# bridge against the real Rust library), **U** the WinApp CLI UI test (`windows/tests/ui/run.ps1`
drives the built app with `winapp ui`).

macOS-only mechanisms are replaced by the Windows way of doing the same job; those rows say so.

## 1. Core, data, command line, MCP (shared, unchanged)

| # | Feature (macOS) | Windows | Check |
|---|---|---|---|
| 1.1 | Rust core: projects, lanes, labels, modules, cycles, tasks, pins, history, archive, search, export/import | Same crate, built as `tavlane_core.dll` | R |
| 1.2 | SQLite store with migrations; same file format | Same `db.rs`, SQLite bundled on Windows | R, C |
| 1.3 | Export format v9, imports of every older version | Same `transfer.rs`; Import/Export menus | R, C |
| 1.4 | `tavlane` command (projects, tasks, show, search, add, edit, move, done, claim, release, archive, restore, delete, help) | `bin/tavlane.exe` | R, CI smoke |
| 1.5 | `tavlane mcp` stdio MCP server | Same binary | R, CI smoke |
| 1.6 | Default store `~/Library/Application Support/Tavlane/Tavlane.sqlite` | `%APPDATA%\Tavlane\Tavlane.sqlite` (CLI and app agree) | R |
| 1.7 | `--store` / `TAVLANE_STORE` | Same | R |
| 1.8 | App reloads within ~1 s after another connection writes (`data_version`) | Same 1 s poll, skipped while dragging/renaming | C, U |
| 1.9 | Swift↔Rust bridge (UniFFI) | C ABI JSON bridge (`core/src/ffi.rs`): panic-safe, null-safe, owned strings freed by Rust; C# `ProjectStore` wrapper | R, C |
| 1.10 | The command reachable from a shell (`~/.local/bin/tavlane` link) | Settings › General › "Add tavlane to PATH" (user PATH) | U (button present) |

## 2. Window and chrome

| # | Feature | Windows | Check |
|---|---|---|---|
| 2.1 | One main window, 1280×800 default, frame saved by name, no Resume | One window, size/position saved in settings, restored on start | U |
| 2.2 | No title bar; sidebar + page on one themed background | `ExtendsContentIntoTitleBar`, a 44 px title strip beside the sidebar (app menu, path), the Window color under the project theme | U |
| 2.3 | Sidebar material + project theme behind window | Mica + project gradient/grain layer | visual |
| 2.4 | Page as rounded card inset by page frame; width 2–16, corners 0–20, on/off (⌥⌘F), full-screen keep/hide | Same settings; F11 full screen | U |
| 2.5 | Sidebar resizable 210–320 by its edge | Same (drag handle) | U |
| 2.6 | Hide sidebar (⌘S); hidden sidebar peeks from left edge (setting) | Ctrl+S: a 52 px strip of icons stands in; peek overlay on pointer at left edge | U |
| 2.7 | Light/Dark/System appearance; accent color choice (project, system + 9) | `RequestedTheme`; the color table in `Theme.cs`, given to the controls as resources per theme | U |
| 2.8 | Dock icon: 10 styles × light/dark, changes at once | Taskbar/window icon rendered at run time from the same drawings; default `.ico` baked into the exe | U |
| 2.9 | "Can't Open Your Data" screen when the store fails | Same | C |
| 2.10 | Error alert "Something Went Wrong" for any store failure | ContentDialog | U |
| 2.11 | One thing open at a time (search, sheets, popovers, prompts) | `Presentation` in `AppModel.Opened()` | C (model), U |

## 3. Sidebar (Arc-style spaces)

| # | Feature | Windows | Check |
|---|---|---|---|
| 3.1 | Search button (⌘K) at top, sidebar toggle | Same | U |
| 3.2 | One project page at a time: tabs Overview, Board, Modules, Labels | Overview, Tasks, Design, Modules; labels are in Project settings (Ctrl+4); the Board tab is named Tasks, and its views are tabs of its page bar (Board, List, Table, Calendar, Timeline) | U |
| 3.3 | Pinned section (tasks, modules), drag to reorder, unpin menu | Same, ListView reorder | U |
| 3.4 | Modules and Labels sections (setting to hide), click filters the board | Same | U |
| 3.5 | Folding section titles, remembered for every project | Same | U |
| 3.6 | Two-finger swipe slides pages with theme blend; give way at 45 %; flick; rubber band; overscroll to "+" page | Horizontal wheel events over the sidebar slide, blend, and snap. Shift + scroll switches one project per gesture | U (Shift + wheel) |
| 3.7 | Click icon / ⌥⌘←→ / ⌃1–9 slide with set-length curve | Ctrl+Alt+←/→, Alt+1–9 | U |
| 3.8 | Bottom bar: project list button, dots (4 visible, scroll, current shows icon, hover shows icon), New Project | Same | U |
| 3.9 | Drag dots to reorder projects | Same (drag and drop) | U |
| 3.10 | Project menu (right-click page/title/dot): Change Icon, Rename, Edit Theme, Project Settings, New Module, Export Project, Archived Work Items, Manage Projects, Archive, Delete | Move up and Move down in place of the two pages; the Archive has its own icon | U |
| 3.11 | Rename project in place | Same | U |
| 3.12 | Empty state "No Projects" with New Project | Without a project there is no sidebar: New project has the window (OB-69) | U |
| 3.13 | Per-project light/dark sidebar (theme mode) | Sidebar `RequestedTheme` per project | visual |

## 4. New Project page

| # | Feature | Windows | Check |
|---|---|---|---|
| 4.1 | Sidebar page after last project (⇧⌘N, +, overscroll) | A page over the open one (`NewProjectPage.cs`, OB-69), Ctrl+Shift+N; the sidebar stays, with nothing chosen | C, U |
| 4.2 | Icon picker, name, key (suggested from name, typed overrides, A–Z0–9 ≤5), preview "Tasks show as KEY-1" | Same, the key itself follows the name; also Folder, What is it for? (or the first lines of README.md), and Import a file | C, U |
| 4.3 | Choose a Theme… (live preview) | Same | U |
| 4.4 | Create (Return) / Cancel (Escape); nothing saved until Create | Same; leaving keeps what was written while the app runs, and Create says under the field what it needs | C, U |
| 4.5 | – | First start: only this page; Look around with sample tasks is in the app menu. Import a file: a Tavlane export, CSV, or GitHub JSON | C |
| 4.6 | – | The new Overview has Give your AI access until it is closed or an agent has changed something | U |

## 5. Theme editor

| # | Feature | Windows | Check |
|---|---|---|---|
| 5.1 | Mode: Auto / Light / Dark | Match app / Light / Dark, as words | U |
| 5.2 | Color field (hue wheel × saturation), up to 3 handles, first drags the rest | Dot-matrix colour field, up to three handles joined by a dashed line; arrows change the chosen one, 1 to 3 choose | U |
| 5.3 | + / − colors | Same, with the count; a new colour is 65° further round | U |
| 5.4 | Swatch pages Vivid / Pastel / Neutral, "No color" | Tabs Bright / Soft / Gray; No colour always there | U |
| 5.5 | Intensity wave slider, grain dial | Strength and Grain sliders with their value (`Off` at 0); Strength 0 draws no colour | U |
| 5.6 | Live preview, saves on close | Same; Reset goes back to how it was when the panel opened; Show in sets the tint scope for all projects | U |

## 6. Icon picker

| # | Feature | Windows | Check |
|---|---|---|---|
| 6.1 | Emoji tab with search and categories | Same; catalog from Unicode emoji data | C, U |
| 6.2 | Icon tab (filled symbols) | Same names stored; drawn with Segoe Fluent Icons via a name map | C |
| 6.3 | Trash clears icon (folder on pages, dot in bar) | Same | U |

## 7. Project page header and tabs

| # | Feature | Windows | Check |
|---|---|---|---|
| 7.1 | Breadcrumb: icon (click: icon picker), name (double-click rename), tab | Same | U |
| 7.2 | Overview: header, stats (Open/In progress/Overdue/Done), progress bar by status, Due soon, Recently completed, Labels and Modules progress | `ProjectView.Overview.cs` (OB-65): name and summary, Next (three tasks: late, today, up next; they open in the panel there), the Brief; at the side the progress line by lane (a part opens its tasks), modules with late counts, the two designs changed last, and the repository. No labels and no recently completed: they are in Project settings, on Home, and in Insights | C (rules), U |
| 7.3 | Board: Layout (Kanban/List), split Filters (type, priority, labels, module, per-filter clear), Display (card fields, backlog column, density, done window), Add work item | Work Items header: count chip, icon view switcher (List, Kanban, Calendar, Spreadsheet, Gantt; Ctrl+Shift+1–5), one Filters button with a chip per filter in use and Clear all, Display, Add work item | U |
| 7.4 | Module scope chip with clear | Same | U |
| 7.5 | Modules tab: cards with progress, menu Edit/Delete/Pin, New Module, empty state | Same, and each card lists its next open tasks; written in place, order by dragging, Hand off in the menu (`ProjectView.Modules.cs`) | C (`ModulePlan`), U |
| 7.6 | Labels tab: cards with progress, View on Board, empty state | No page of its own: the Labels section of Project settings (OB-68); a label's count opens Tasks filtered to it | U |

## 8. Board (Kanban)

| # | Feature | Windows | Check |
|---|---|---|---|
| 8.1 | Lanes (Backlog first if shown), width 240–300 fit to window, horizontal scroll | Same | U |
| 8.2 | Lane header: status icon, name, count, +, ⋯ menu (Rename, Counts As, Move Left/Right, Delete) | Same | U |
| 8.3 | Add lane (+ column) | Same | U |
| 8.4 | Cards: type+ID, title (3 lines), priority, labels (>2 collapse), module, due (overdue red); density; solid/glass style; selected ring; hover | Same; "Glass" is a translucent brush, no Acrylic | U |
| 8.5 | Click title of selected card renames in place | Same | U |
| 8.6 | Inline new task field top/bottom per setting, Return keeps adding, Escape closes | Same; Shift-click on lane header/footer add or lane menu "New task with details" opens the full work item sheet for that lane | C, U |
| 8.7 | Drag cards between/within lanes, placeholder, lifted overlay, landing glide 0.17 s, edge auto-scroll, no gap | Pointer-driven drag with a lifted card, reflow, and a landing glide | U (`winapp ui drag`) |
| 8.8 | Done lanes hide older finished tasks (7/30 days/all) with "N older hidden" | Same | C (filter), U |
| 8.9 | Card context menu: Rename, Pin, Status, Priority, Type, Labels, Copy ID, Release from Agent (when one holds it), Archive, Delete | Same | U |
| 8.10 | Delete key deletes selected (asks if setting), Escape deselects, click empty deselects | Same | U |
| 8.11 | Empty lane hint ("Drop tasks here" / "No matching tasks") | Same | U |
| 8.12 | Agent claims: a chip with the agent's name on cards an agent holds (caution color when blocked), an Agent row with Release in the task panel, Task › Release from Agent (⌥⌘L) | Same chip and row (board and list), palette command, seeded claim; Ctrl+Alt+L | C |

## 9. List layout

| # | Feature | Windows | Check |
|---|---|---|---|
| 9.1 | Sections per lane with status, count, + | Same, in the order In Progress, To Do, Backlog, Done; every group folds; the band of the group being read stays at the top; the plus on a band opens a line at the top of its group | U |
| 9.2 | Rows: type, ID, title (double-click rename), module, 2 labels, due, priority; selection; context menu; Delete | One line a task in fixed columns: box, status ring, ID, title, agent, first label, module, priority, due date; a double click opens the sheet; rows are made as they scroll into view | U |
| 9.3 | (Windows only) Tick several rows and change them together, with one Undo; drag a row within and between groups; keys: arrows, Left/Right fold, Space, Ctrl+Return, S P L M D | `ProjectView.List.cs`; the core's `update_tasks` | U, R |
| 9.4 | (Windows only) Table: a row a task, a column a property (Task, Status, Priority, Label, Module, Due, Type; Start, Created, Completed, Commit behind a plus), one active cell, edited from the keyboard; columns sort, hide, resize, fit, and move; copy and paste as tab-separated text | `ProjectView.Spreadsheet.cs`, rules in `Spreadsheet.cs` | C (rules), U |
| 9.5 | (Windows only) Calendar: a month or a week whose rows fill the page, tasks on their due date and bars from start to due date, a No date column that folds; drag a task or an end of a bar, with Undo; a field in the day adds; "N more" lists a day; keys: arrows, Page Up/Down, Home, Return, N, Alt with an arrow | `ProjectView.Calendar.cs`, rules in `CalendarPlan.cs` | C (rules), U |
| 9.6 | Gantt: read-only bars by module, zoom | Timeline: a line a dated task under its module, names at the left, a bar from start to due date; drag a bar or an end, Alt with an arrow, with Undo; `blocks` links on hover and focus; tasks without dates drag in or take a date from Set date; a module folds; Days, Weeks, Months (menu, Ctrl with the wheel), T for today | `ProjectView.Gantt.cs`, rules in `Gantt.cs` | C (rules), U |

## 10. Task panel (inspector)

| # | Feature | Windows | Check |
|---|---|---|---|
| 10.1 | Opens beside the page when a task is selected on Board; Details / History tabs; expand (⌘O); close (Escape) | Laid over the right of the page, which keeps its size; no tabs, History is a line that opens in place | U |
| 10.2 | Breadcrumb with Copy ID | Same | U |
| 10.3 | Title: saves after 2 s pause, Return, leaving, ✓ button | Same without the ✓ button: saving shows nothing; Escape puts the title back | U |
| 10.4 | Status, Type, Priority, Labels (+ menu, Manage Labels…), Due date (calendar, Today, No Due Date), Module | One row of buttons for the facts that are set, Add for the rest; each opens a list to type in; also Start date and Commit | U |
| 10.5 | Notes: Markdown live preview editor; saves like title | Same (see 13) | U |
| 10.6 | Created / Updated / Completed timestamps | In the opened History: who made and finished it, and when | U |
| 10.8 | (not on the Mac) | On the task's full page a task that waits in review has Approve and Send back, with who finished it and when | `Saves.cs` C, `TaskPage.cs` U |
| 10.7 | History: change rows with icon, time, old → new (strikethrough), empty state | Same | U |

## 11. Work item sheet

| # | Feature | Windows | Check |
|---|---|---|---|
| 11.1 | New work item (⌘N): project breadcrumb, title, notes, Status, Type, Priority, Labels, Due (Today/Tomorrow/week/two weeks/none), Module | A window of its own over a scrim (`TaskSheet.cs`, OB-58), with start date, type, and how to test under More, pictures in the description (OB-108); words in the title are read as facts (`!high`, `tomorrow`, `#Blog`), with Keep as text; a draft left with something written is there the next time | C, U |
| 11.2 | Create more toggle; Return in title creates; ⌘↩ creates; Cancel/Escape | Add another keeps the facts; Return in the title goes to the description; Ctrl+Enter adds from anywhere; Escape or a click outside closes; pasted lines offer a task each | U |
| 11.3 | Edit existing (⌘O / expand): heading is the ID, Save | The task as a page of its own (`TaskPage.cs`, OB-56), not a sheet: a bar (Tasks to go back, Saved, Pin, More), id, title, description, How to test with its checked count, Linked cards, Files as thumbnails, Activity with Restore and Show older; the facts on lines at the right, or the panel's row under 1,000 px; no Save, the text saves as in the panel; Esc, Alt+Left, and the mouse's back button go back, Ctrl+Up and Ctrl+Down to the task before and after | U |
| 11.4 | Module filter pre-fills module | Same | C |
| 11.5 | (Windows only) Hand off: a task, a project, or a diagram as one Markdown text for any AI (Ctrl+Shift+H, or the button on the task's page) | `HandOff.cs` over the core's `get_handoff`: parts with their words, remembered per kind; Copy context, Copy command | U |

## 12. Home

| # | Feature | Windows | Check |
|---|---|---|---|
| 12.1 | Greeting by hour + date | Same, with what is due and late in one sentence | C (words), U |
| 12.2 | Overdue, Due this week, In progress (across projects, with project) | Working now, Today (late, due, in review), Up next, Since yesterday | C, U |
| 12.3 | Project progress tiles | Same, one fact each | U |
| 12.4 | Empty state | One field and Import a file | U |

## 13. Markdown notes editor

| # | Feature | Windows | Check |
|---|---|---|---|
| 13.1 | Live preview: caret line raw, other lines formatted; all formatted when unfocused | RichEditBox with the markers hidden on every line, the caret's included (OB-26); a formatted view when unfocused | C (styler), U |
| 13.2 | Headings 1–6, bullets, numbered, checklists (click toggles), quotes, rules, fenced code, inline code, bold, italic, strikethrough, links (click opens) | Same, styler shared in Tavlane.Core | C |
| 13.3 | Ctrl+B / Ctrl+I wrap selection | Same, and pressed again they take it off (`MarkdownEdit` in Core) | C, U |
| 13.4 | Code block panel with language label, copy button, syntax colors for ~25 languages | Same highlighter ported | C |
| 13.5 | Editor grows with text | Same | U |
| 13.6 | (Windows only) Formatting toolbar on every description field, list keys (Enter, Backspace), link box | `MarkdownEditor.cs`, rules in `MarkdownEdit.cs` | C (rules), U |

## 14. Search and command bar (⌘K)

| # | Feature | Windows | Check |
|---|---|---|---|
| 14.1 | Overlay, dimmed backdrop, search across projects/work items/modules | Same, with designs, commands, and settings in groups (OB-66) | C, U |
| 14.2 | Commands (app, project, selected task: rename, done, pin, archive, delete, move to lane, priority) with prefix matching; actions first when the first word starts a command | Every command of `Commands.cs` that can run now; the group with the best match first; `>`, `#`, `@`; Change status, Set priority, and Move to a module ask in the same window | C, U |
| 14.3 | Up/Down/Return/Escape, hover highlights | Same, and Page Up/Down, Home, End, Ctrl+Enter (hand off), Backspace (a step back) | U |

## 15. Projects list, Archive, Project Settings, Modules

| # | Feature | Windows | Check |
|---|---|---|---|
| 15.1 | All Projects (⌘P): filter, open counts, keys, keyboard, Manage…/New Project | Ctrl+P flyout | U |
| 15.2 | Manage Projects (⌥⌘P): reorder by drag, archive, restore, delete (confirm) | The project switcher (Ctrl+P): drag, Alt+Up and Alt+Down, the menu; the Archive page restores and deletes (OB-70) | U |
| 15.3 | Archived Work Items: restore, delete for good (confirm), relative time | The Archive page (OB-70): every project's tasks, designs, and archived projects in one list, read 100 at a time; open for reading, Undo | C, U |
| 15.4 | Project Settings (⌥⌘,): name, key (validated), description, icon, Edit Theme…, labels add/rename/recolor/delete | A page (OB-68), Ctrl+Alt+,: also board columns, repository, agents, archive and delete | U |
| 15.5 | Module editor (new/edit) | Same | U |
| 15.6 | Delete project / lane / task confirmations; rename lane prompt | `States.cs`, `Dialogs.cs`: the button names the result, and a task, column, or module comes back with Undo | U |

## 16. Settings (⌘,)

On Windows a page of the main window (`SettingsPage.cs`, OB-67), not a window of its own.

| # | Group | Settings | Check |
|---|---|---|---|
| 16.1 | General | Start with (Home/last project), ask before deleting, check for updates; sidebar: peek on the left edge, swipe, show modules and labels, show Up next | U |
| 16.2 | Appearance | Theme as three pictures, accent, density, project theme (window/sidebar/off) with Edit theme, page frame (on, width, corners, full screen), tinted search and menus, animations, app icon and its look | U |
| 16.3 | Tasks | New task position, card style, card fields, backlog column, Done lanes, done window | U |
| 16.4 | Agents | The command on PATH (install, remove), a Test per tool (does the command answer, is the tool set up), set-ups for Claude Code, WSL, Codex, Gemini CLI, and an `mcp.json`, what an agent may do, instructions to copy, who used it last | C (last agent), U |
| 16.5 | Data | Data file path and size + Open folder, daily automatic backups (14 kept), last backup, Show backups, Back up now, Import, Export, memory and disk, prototype data | C (backups), U |
| 16.6 | About | Version and Check for updates, what is new, licences, links | U |
| 16.7 | (Windows only) Messages, errors with Details, the question when you and an agent changed one text, the page for a store that can't be opened (Try again, Open the folder, Restore a backup) | `ToastHost.cs`, `States.cs`, `Saves.cs`, `App.cs` (OB-71) | C, U |
| 16.7 | Settings persisted; test runs use cleared settings and `APP_SET` | `%APPDATA%\Tavlane\settings.json` | C |
| 16.8 | Search settings (on the page and from ⌘K / Ctrl+K), jump and highlight | `SettingsCatalog` + the bar's search field + `Reveal` | C, U |

## 17. Menus and keyboard shortcuts

Every action has a menu item (title-bar `MenuBar`: File, View, Project, Task) and a shortcut. Mapping:
⌘→Ctrl, ⇧→Shift, ⌥⌘ and ⌃⌘→Ctrl+Alt, ⌃digit→Alt+digit, ⌘,→Ctrl+, .

| macOS | Windows | Action |
|---|---|---|
| ⌘N / ⇧⌘N | Ctrl+N / Ctrl+Shift+N | New work item / project |
| ⌃⌘I, ⌃⌘R, ⇧⌘T, ⌥⌘, | Ctrl+Alt+I, Ctrl+Alt+R, Ctrl+Shift+T, Ctrl+Alt+, | Icon, rename, theme, project settings |
| ⌃⌘M, ⌥⌘E, ⌃⌘A | Ctrl+Alt+M, Ctrl+Alt+E, Ctrl+Alt+A | New module, export project, archive project |
| ⇧⌘I / ⇧⌘E | Ctrl+Shift+I / Ctrl+Shift+E | Import / Export |
| ⌘K, ⌘0, ⌘1–4 | Ctrl+K / Ctrl+Shift+P, Ctrl+0, Ctrl+1–5 | Search, Home, tabs (Windows has one more, Design on Ctrl+5; Ctrl+6 adds a prototype to it) |
| ⌥⌘← / ⌥⌘→, ⌘P, ⌃1–9 | Ctrl+Alt+← / → (or Ctrl+Tab / Ctrl+Shift+Tab), Ctrl+P, Alt+1–9 | Projects |
| ⌥⌘F, ⌘S | Ctrl+Alt+F, Ctrl+S | Page frame, sidebar |
| ⌘O, ⇧⌘R, ⌘], ⌘[, ⌘↩ | Ctrl+O, Ctrl+Shift+R, Ctrl+], Ctrl+[, Ctrl+Enter | Task open, rename, next/previous lane, done |
| ⌘, | Ctrl+, | Settings |
| — | Ctrl+/ | Keyboard shortcuts cheat sheet |

Destructive items have no text-editing shortcut (Delete only acts on the board/list, not in fields).

## 18. Test hooks and tooling

| # | macOS | Windows | Check |
|---|---|---|---|
| 18.1 | `APP_STORE` (only in /tmp for tests), `APP_SEED=1`, `APP_SET` | Same variables; test stores must be under `%TEMP%` | U |
| 18.2 | Seed data (3 projects) | Ported | C, U |
| 18.3 | `mac/tools/snap.sh` snapshot checks (MODAL, SHORTCUT, SEARCH, NEWPROJECT, PROJECTMENU, PROJECTLIST, PINS, COMMAND, RENAME, HISTORY, CREATE, MARKDOWN, EDIT, DROP, AGENT, ARCHIVE) | `windows/tests/ui/run.ps1` with WinApp CLI (`winapp ui`) + screenshots light/dark | U |
| 18.4 | Release: DMG on tag | GitHub Actions `release.yml`: self-contained zips (x64, arm64) with app + `tavlane.exe`, attached to the release after the DMG job | CI |

## Not ported, on purpose

- macOS-only mechanics with no Windows counterpart: the AppKit right-click fallback menu
  (`SidebarMenuFallback`, a SwiftUI bug workaround), the traffic-light repositioning, `ApplePersistenceIgnoreState`,
  the `.icns` gray-box rules, and the memory stress runner (`mac/tools/stress.sh`, measures AppKit/SwiftUI leaks).

## Native bridge pointer ownership

Pass UTF-8, NUL-terminated strings to the C ABI. Optional arguments may be null. If supplied, the error pointer passed to `ob_store_open` must point to writable storage for one pointer. Use an open handle for calls, close it once with `ob_store_close`, and release each returned string once with `ob_string_free`.
