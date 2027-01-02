# Tavlane — Feature Parity Matrix

Features are listed vertically, platforms horizontally: **macOS** (SwiftUI app in
`mac/Sources/Tavlane/`), **Windows** (WinUI 3 app in `windows/src/Tavlane.App/` +
`windows/src/Tavlane.Core/`), **Linux** (GTK 4 app in `linux/src/`). A shared Rust
core (`core/`) sits underneath all three.

## How to read this matrix

- ✅ — implemented in that platform's GUI
- ◐ — implemented with a divergence or limitation (stated in the cell)
- ❌ — no GUI surface; annotated `CLI` when the core CLI/MCP binary still provides it
- Cells judge the **GUI**. "The bridge exposes it" is not counted as present — the
  shared-core analysis found several capabilities that every bridge can call but a
  given GUI never does (e.g. cycles, item links on macOS/Linux).

Method: derived from source (all Swift files in `mac/Sources/Tavlane/`, all C# under
`windows/src/`, all Rust under `linux/src/`, plus `core/src/store.rs`, `core/src/ffi.rs`,
`core/src/agent.rs`, `core/src/connector/`), 2026-12-12, then re-audited cell by cell
against the code the same day. `windows/PARITY.md` was treated as untrusted and checked
against the code — corrections are in Appendix B. There are no TODO/stub implementations
in any app; every ❌ below is an absent feature, not a broken one.

## Summary

Counts generated mechanically from the tables below (179 feature rows; a cell's first
symbol decides it, so "❌ GUI · ✅ CLI" counts as ❌).

| Platform | ✅ Full | ◐ Partial | ❌ Missing in GUI | Rows |
|---|---|---|---|---|
| macOS | 154 | 11 | 14 | 179 |
| Windows | 138 | 26 | 15 | 179 |
| Linux | 124 | 29 | 26 | 179 |

The macOS cells of the redesign (from 2026-12-30 on) describe code that has not been compiled or run on a Mac yet.
The macOS and Linux cells for the Gantt layout, start date, progress ring, Modules list view,
project description, and wide Home and Overview describe code written on a Windows PC: Linux is
type-checked and linted, macOS is not built yet, and neither has been seen on screen.

Headline gaps:

- **macOS** is the most complete GUI (only one with connector management, commit details,
  read-only outside-link chips). Board
  display options (layout, backlog, density, swimlanes, done window, card fields/style)
  are still one global setting; Windows keeps them per project.
- **Windows** matches macOS on everyday features but is capped by its bridge and wrapper:
  `core/src/ffi.rs` has no `commit_details` or `resolve_commit`, and no connector hub (that is UniFFI-only); the
  C# wrapper (`ProjectStore.cs`) skips some dispatched methods (including
  `save_project_settings`) — so no connectors UI, no outside links, and history restore
  only for a task, on its full page.
- **Linux** has the redesign's pages like Windows, but the longest missing list (no connectors,
  commit details, or board settings per project). Its single binary delegates all arguments to the core CLI, so it is
  **CLI-complete** despite the GUI gaps.
- **Cycles are missing in all three GUIs and in the CLI/MCP**: the core store has full CRUD
  (reachable only through UniFFI/FFI, called by no GUI); cycle data round-trips through
  export/import/sync untouched. The sync feed (`changes`/`apply`/`batch`) is CLI-only on
  every platform, by design.

## 1. Window & navigation

| Feature | macOS | Windows | Linux |
|---|---|---|---|
| Single main window, custom chrome | ✅ hidden titlebar, traffic lights over sidebar | ✅ a 44 px title strip beside the sidebar: app menu button, the path of project and page, the system's buttons | ◐ hidden titlebar; only the sidebar top drags the window (own colored window-control dots, hidden with the sidebar) |
| Sidebar resize by dragging its edge | ✅ 200–320pt, persisted | ✅ 200–320px (224 by default), persisted on release | ❌ fixed 224 px, no handle |
| Hide/show sidebar | ✅ ⌘S, to a 52pt strip of icons; the strip by itself under 860pt of window | ✅ Ctrl+S, animated; hidden it is a 52 px strip of icons (Search, New task, Home, the pages), also under 860 px | ✅ Ctrl+S, not animated; below 1100px it also hides while a task is open |
| Peek sidebar from the left edge when hidden | ✅ 6pt strip, 350ms grace; stays while something of it is open | ✅ 8pt strip over the icon strip, closes as the pointer leaves (no grace) | ❌ |
| Page frame (rounded card inset around the page) | ✅ off by default; width/corner/full-screen options | ✅ same options, Ctrl+Alt+F | ◐ fixed card (12px corners, 8px inset, none on the left beside the sidebar), always on; no options or shortcut |
| Window size/position persisted | ✅ frame autosaved by name | ✅ bounds incl. maximized, 800×560 min | ❌ no persistence in code |
| Launch failure screen + error surfacing | ✅ a page says where the data is and what went wrong, with Try again, Open the folder, and Restore a backup; other errors are messages that stay until closed, a store that stops answering one with Try again | ✅ failure window + closable InfoBar | ✅ a page in the window says where the data is and what went wrong, with Try again, Open the folder, and Restore a backup; other errors are messages that stay until closed, a store that stops answering one with Try again |
| One-open-at-a-time overlay rule | ✅ 15 presentation cases, mutually exclusive | ✅ Presentation enum, mutually exclusive | ◐ New task, Search, and questions over the window (`layer.rs`), Settings, New project, and the Archive over the page; a few prompts for a name are still windows of their own |
| Project dots + number-key project switching | ✅ ⌃1–9, ⌥⌘←/→, ⌘P list under the project's name (no dots any more) | ◐ no dots: a switcher under the project's name (Ctrl+P) lists the projects with open counts and Alt+1–9, filters from nine on, reorders by dragging; Alt+1–9, Ctrl+Alt+←/→, Ctrl+Tab, the swipe | ✅ no dots: a switcher under the project's name (Ctrl+P) lists the projects with open counts and Alt+1–9, and reorders by dragging; Alt+1–9, Ctrl+Tab, Ctrl+Alt+Left and Right |
| Swipe/wheel pager between projects | ✅ trackpad swipe over the sidebar, rubber-band + overscroll "+" page | ✅ horizontal wheel over the sidebar (Shift-wheel anywhere) + overscroll "+" page | ◐ sideways scroll over the sidebar steps one project; no slide, overscroll page, or theme blend |
| Mouse back/forward buttons switch project | ✅ buttons 3/4 over the sidebar, while swipe switching is on | ✅ XButton1/2 anywhere in the window, always on | ❌ |
| Drag bottom-bar dots to reorder projects | ✅ system drag in the ⌘P list | ❌ (↑↓ buttons in Manage Projects only) | ❌ (menu Move left/right only) |

## 2. Projects

| Feature | macOS | Windows | Linux |
|---|---|---|---|
| Create project | ✅ a page of its own over the one that is open; what is written is kept while the app runs | ✅ a page of its own over the one that is open; what is written is kept while the app runs | ✅ a page of its own over the one that is open; what is written is kept while the app runs |
| Suggested/derived project key while typing | ✅ the key follows the name until it is changed; checked with the core 200 ms after the last key | ✅ the key follows the name until it is changed; checked with the core 200 ms after the last key | ✅ the key follows the name until it is changed; checked with the core |
| New project with its folder, its notes (or the first lines of README.md), and an import (a Tavlane export, CSV, or GitHub JSON); first start is this form alone, sample tasks in the menu; a card on the new Overview to set up an AI | ✅ the same page (`NewProjectPage.swift`) and the same access card | ✅ one transaction; the card closes when an agent first changes something | ✅ the same page (`new_project.rs`) and the same access card |
| Rename project inline | ✅ in the sidebar: ⌃⌘R, menu | ◐ sidebar header only, from the project menu's Rename (no double-click; not on the page header) | ◐ in Project settings only |
| One project menu everywhere | ✅ the same from the path, sidebar, list, menu bar, and Home's cards | ✅ same from sidebar header, the switcher's rows, Home tiles (page header has none) | ◐ shorter menu (no Rename or New Module; adds Move left/right); page-header ⋯ and dot right-click only; Home tiles have none |
| Manage projects (list, reorder, archive/restore, delete) | ✅ the project list (⌘P): drag, or Move Up and Move Down in the project menu; the Archive page (⌥⌘P) restores and deletes | ✅ the project switcher (Ctrl+P): drag, Alt+Up and Alt+Down, or the menu to reorder, and to archive; the Archive page restores and deletes | ✅ the project switcher (Ctrl+P): drag to reorder, and the project menu to archive; the Archive page restores and deletes |
| Archive / restore project | ✅ with Undo | ✅ | ✅ archived in Project settings or from the project menu; restored on the Archive page, with Undo |
| Delete project with confirmation | ✅ says how many tasks and design pages go, offers an export, asks for the key | ✅ in Project settings: says how many tasks and design pages go, offers an export, asks for the key | ✅ the same: what goes with it, an export first, and the key typed |
| Project Settings | ✅ `ProjectSettingsView.swift`: the same sections as on Windows, and Connectors; every change saves by itself, a refused one says why in its row, a new key asks first | ✅ a page over the project's: Details, Board columns, Labels, Repository, Agents, Archive or delete; every change saves by itself, a refused one says why in its row and keeps what was typed, a new key asks first | ✅ `project_settings.rs`: the same six sections, saving, refusals, and Undo |
| Git repository linking in GUI | ✅ on the Overview: Link a folder, then a menu: Finder, Terminal, copy its path, choose another, Unlink with Undo; the path field in Project settings too | ✅ on the Overview: Link a folder (a folder chooser), then a menu: open it, a terminal in it, copy its path, choose another, Unlink with Undo | ✅ on the Overview: Link a folder, then a menu: open it, a terminal in it, copy its path, choose another, Unlink with Undo |
| Project color as its own picker | ❌ color token assigned by rotation at creation, never editable; theme colors are separate | ◐ theme's first color becomes the project color | ❌ color token assigned by rotation at creation, never editable; theme colors are separate |
| Project icon picker (emoji + symbols + clear) | ◐ search in emoji tab only; 111 SF Symbols (mostly filled) | ◐ search in emoji tab only; 19 symbols drawn from vector paths, rest mapped to Segoe glyphs (some shared) | ◐ search in emoji tab only; 111 symbols redrawn from Phosphor paths |
| Tabs Overview/Work Items/Modules/Labels with shortcuts | ✅ ⌘1–5: Design is ⌘5, and the older tabs keep their numbers; ⌘6 adds a prototype to it | ✅ Ctrl+1–5: Design (Ctrl+5) comes after Tasks, and the older tabs keep their numbers; Ctrl+6 adds a prototype to it | ✅ Ctrl+1–5, as on Windows |

## 3. Board, list & lanes

| Feature | macOS | Windows | Linux |
|---|---|---|---|
| Work Items header: count of the items the view shows, icon view switcher with a shortcut per view, one Filters button with a chip per filter in use | ✅ views as tabs with ⌥⌘1 and up, one Filter menu with a chip a filter, "4 of 11 tasks" | ◐ a 48 px page bar: the views as tabs with a shortcut each (Board, List, Table, Calendar, Timeline), Filter with a chip per filter in use and its count, View, Insights; no count of the items (the sidebar has the open ones) | ✅ the same 48 px bar: the views as tabs (Ctrl+Shift+1 to 5), Filter, Display, Insights, and a second bar with a chip per filter, "4 of 11 tasks", and Clear |
| Kanban board with backlog-first column toggle | ✅ 268pt lanes, the board scrolls sideways | ✅ lanes 268px, the board scrolls sideways when they don't fit | ✅ 268px columns, the board scrolls sideways |
| Board cards: type/id/title/property chips | ✅ four things at most; type, start date, and who made it on request | ✅ priority, start and due date as one range (red when overdue), module, labels (one "N labels" chip past one), agent, blocked; the chips change the value in place; an item without dates gets a calendar button on hover | ✅ id, bug mark, priority, title, first label, module, due date, who is working on it, Blocked; type, start date, and maker in Display, off by default |
| Priority fades to neutral gray on done items | ❌ stays in priority color | ✅ Urgent badge and signal bars use gray/tertiary on board, list, and Home; green reserved for Done/Improvement | ❌ stays in priority color |
| Card density Comfortable/Compact | ✅ | ✅ | ✅ |
| Click card selects; click title again renames inline | ✅ board; in List, double-click the title renames | ◐ board only; in List, double-click opens the task's full page | ◐ click selects; no inline rename (panel title only) |
| Drag card between lanes / reorder in lane | ✅ live lifted overlay, glides into slot | ✅ ghost card, 185ms landing glide | ✅ the desktop's own drag: the card lifts, turned a little, a gap opens where it lands and the cards slide; Undo for 5 seconds |
| Swimlanes None/Module/Priority/Label, collapsible | ✅ (collapse state session-only) | ✅ (collapse state in-memory) | ✅ kept, folded groups too |
| Swimlane drag reassigns module/priority/label | ✅ | ◐ reassigns; dropping into another cell of the same lane doesn't reorder | ✅ and lands at the gap |
| Inline new-task field per lane | ✅ at the top of the lane, stays open after each task | ◐ position setting, stays open after each task; New task stays pinned under the cards while they scroll; no field with swimlanes on (header "+" does nothing there) | ✅ the header's plus opens it at the top; stays open after each task; with swimlanes the plus opens New task |
| Add lane | ✅ starts In Progress | ✅ starts In Progress | ✅ in Display and the column menu; starts In Progress |
| Lane rename / retype (Counts As) / move / delete | ✅ "…" and right-click menus; delete sends tasks to the previous board lane, else next, else Backlog | ✅ same | ✅ the header's menu or a right-click; a double click renames; Delete asks where the tasks go, with Undo |
| Empty-lane hints | ✅ "Drop tasks here" / "No matching tasks"; "Empty" in swimlane cells | ◐ plain lanes only; swimlane cells are an empty bordered box | ❌ no empty-lane hint (cards + New task row only) |
| Gantt view (bars from start to due date by module, three scales, today mark) | ✅ named Timeline; bars and their ends drag by whole days, `blocks` links on hover | ✅ named Timeline: drag a bar to move both dates, or an end for one, with Undo; Alt with an arrow moves it by a day; `blocks` links show as curves for the task under the pointer or the keyboard; open tasks without dates open as lines under the last module and drag onto a day or take one from Set date; a module folds; the first to start is on top; a bar holds the status ring and the due date, with a Late edge once overdue; a line per module from its first to its last date | ✅ named Timeline: drag a bar or an end of it, with Undo; Alt with an arrow; `blocks` links as curves for one task; open tasks without dates open under the bars and drag onto a day |
| Gantt scales Week/Month/Quarter kept per project, ISO week numbers in the header, Duration column, today column, arrows to bars out of view, row count | ◐ one scale for all projects; no week numbers, no arrows to bars out of view | ✅ the scale is a menu (Days, Weeks, Months) and Ctrl with the wheel; the week number is in a day's tooltip; today is a line; the duration shows on a task's line under the pointer | ◐ Days, Weeks, Months by a menu or Ctrl with the wheel, duration on a task's line, today line, arrows to bars out of view; the scale is one for all projects, no week numbers |
| Calendar view (month or week, always with the weekend; the week number on each row; items on their due date, bars from start to due date; Today, first weekday) | ✅ | ✅ rows fill the page; drag to another day moves the dates, either end of a bar its start or due date, with Undo; `+`, `N`, or a double click on a day adds a task due that day in a field in the day; what a day has no room for is "N more", which lists the day; arrow keys between days, Alt with an arrow moves a task; Month, Week, and the first weekday in the View menu, kept per project | ✅ drag to another day or an end of a bar, with Undo; `+`, `N`, or a double click adds a task due that day; "N more" opens the day's list; the settings are one for all projects |
| Calendar: items without a due date listed beside the grid, draggable onto a day, and back to take the date away | ✅ | ✅ a column at the right that folds to a strip | ✅ a column at the right that folds to a strip |
| Table view (a row per item, a column per property, fixed first column, values changed in the cell, title edited in place; was Spreadsheet) | ✅ named Table | ✅ Status, Priority, Label, Module, Due, Type, and behind a plus Start, Created, Completed, Commit; rows made as they scroll into view; one active cell moved by the arrow keys, Return, F2, or typing edits it, Space opens the task; New task as the last row | ✅ the same columns; a value chosen goes on to the cell below |
| Table: dates take words (today, fri, jan 3); Delete empties a cell; copy and paste of cells and rows as tab-separated text, saved together or refused with the first value that doesn't fit | ✅ | ✅ | ✅ |
| Table: sort by a column (header click: up, down, board order; or the menu of each header, which also hides the column and fits it to its content), hide columns, change widths, drag a column to another place, kept per project | ✅ widths, order, hidden columns, and sort kept per project | ✅ | ✅ |
| Insights for a project (called Analytics before; from the Tasks page bar, the app menu, and the command bar): how many tasks are done this week, open, late, and in progress, each a button that shows those tasks | ✅ a page in place of the Tasks page (`InsightsView.swift`); also in the View menu, ⇧⌘Y, and ⌘K | ✅ a page in place of the Tasks page; the numbers come from the core (`project_analytics`); archived tasks count only in what was finished, or nowhere when the period menu says so | ✅ `insights.rs`: a page in place of the Tasks page; the numbers come from the core; archived tasks count only in what was finished, or nowhere when the period menu says so |
| Insights charts: finished tasks over the last 12 weeks or months with the same numbers as a table to copy; open tasks by status; who finished them (you or an agent); open tasks by priority, label, module, and type | ✅ drawn by the app; under three finished tasks a line says so | ✅ drawn by the app; under three finished tasks only the four numbers and a line show; the period and whether archived tasks count are kept | ✅ drawn by the app; under three finished tasks only the four numbers and a line show; the period and whether archived tasks count are kept |
| List view grouped by lane | ✅ rows drag between and inside groups | ◐ rows drag within and between groups; groups read In Progress, To Do, Backlog, Done; always shows backlog, ignores swimlanes | ✅ In Progress, To Do, Backlog, Done; only the rows near the view exist; rows drag within and between groups |
| List rows: chips that change the value in place (status, priority, start and due date as one range, module, labels), every group folds (kept per project), quick add and Load more under each group | ✅ every value is a button that opens its list; groups fold, quick add in the group | ✅ the row's status ring, label, module, priority, and due date each open their list in place, as do the keys S P L M D; every row is there (made as it scrolls into view), so no Load more; every group folds, a Done one by the Done lanes setting | ✅ status, label, module, priority, and due date each open their list; every group folds, quick add at its top |
| List: tick several rows (Shift-click a range) and change status, priority, label, module, or due date on all, or archive them, saved together with one Undo | ✅ one save, one Undo | ✅ | ✅ |
| List by keyboard: arrows between rows, Left and Right fold and open a group, Space ticks, Ctrl+Return finishes, a group's band stays at the top while its rows scroll | ✅ | ✅ | ✅ and S, P, L, M, D open the lists |
| Task context menu (card and row) | ✅ rename, pin, status/priority/type/labels, copy ID, release, archive, delete | ✅ same + Open…, Add Link… | ◐ copy ID, move to lane, pin, release, archive, delete; no rename or field pickers in the menu (S, P, L, M, D open them) |
| Delete key deletes selected task, Esc deselects | ✅ ⌫ on board and List (honours confirm setting); Esc on board and in panel | ◐ board: Delete (honours confirm setting) and Esc; no Esc in List or panel | ✅ Delete on a card or row (asks first unless the setting is off); Esc clears the ticked rows, then closes the panel |
| Keyboard move to prev/next lane, mark done | ✅ `[` `]` and ⌘↩ | ✅ Ctrl+`[`/`]` and Ctrl+Enter | ✅ on the card or row with the keyboard, else the open task; to the top of the lane |
| Done lanes time window (7d/30d/all) | ✅ | ✅ | ✅ |
| Done lanes collapse/hide (Expanded / Collapsed rail / Hidden) | ✅ open, folded, or hidden; ⇧⌘D | ✅ per-project setting, collapsed by default, List drawer, drag-to-Done drop target, Ctrl+Shift+D | ✅ Folded, Open, Hidden in Settings; Ctrl+Shift+D |
| Any lane folds to a narrow strip (kept per project) that still takes a dropped card | ✅ kept on this Mac, shared with the List | ✅ Collapse button in the lane header and the lane menu, open by clicking the strip or Return on it; shared with the List view's groups | ✅ |
| Board by keyboard: arrows between cards and lanes, pick a card up with Space and move it with the arrows (each step announced), Ctrl+[ and Ctrl+] a lane left or right, Ctrl+Return finishes | ✅ not with swimlanes: Space picks up on the plain board only | ✅ | ✅ each step said in a message |
| Undo after a card is moved to Done (a message for 5 seconds) | ✅ after every move by hand; ⌘Z too | ✅ | ✅ after every move |

## 4. Task detail & creation

| Feature | macOS | Windows | Linux |
|---|---|---|---|
| Inspector panel with Details/History tabs | ✅ over the right of the page, 340 to 640 pt, facts in a row, History folded to one line | ✅ 400px panel laid over the page (340 to 640 by its edge, kept), in every Tasks view; is one line under the task that opens in place, not a tab; the facts are one row of buttons with pick lists | ✅ 400px panel laid over the page (340 to 640 by its edge, kept); History is one line under the task that opens in place; the facts are a row of buttons with pick lists; Add for the unset ones |
| Expand panel to full edit sheet (⌘O) | ✅ | ✅ Ctrl+O opens the task as a page of its own, not a sheet: Back (Esc, Alt+Left, the mouse's back button) returns to the Tasks page as it was, the text saves as in the panel (Saved, Saving), the facts are lines at the right (the panel's row under 1,000 px), then Linked as cards, Files, and Activity; Ctrl+Up and Ctrl+Down go to the task before and after | ✅ Ctrl+O, a double click on a card or row, or the panel's button opens the task as a page of its own; Ctrl+Up and Ctrl+Down go through the list it came from; Alt+Left, Escape, and the mouse's back button go back |
| Title/notes autosave with dirty indicator | ✅ 2s pause, Return, blur, or ✓ | ✅ 2s pause, ✓ buttons, Return, blur | ✅ 2s pause, Return in the title, on leaving, and on closing; Saved and Saving on the full page |
| Status/Type/Priority/Module editing in panel | ✅ | ✅ status moves task to top of lane | ✅ pick lists |
| Labels editor in panel | ✅ | ✅ chips + toggle menu | ✅ a pick list that stays open, with New label |
| Start date editing (never after the due date) | ✅ | ✅ calendar and No start date in the panel, on the full page, and in New task (More) | ✅ a calendar, a few near days, or words (`jan 3`), in the panel and on the full page |
| Due date editing | ✅ | ◐ calendar + clear (✕) in panel, no Today shortcut there; presets in sheet | ✅ a calendar, a few near days, or words (`fri`), in the panel and on the full page |
| Created/Completed timestamps in panel | ✅ | ✅ Created, Updated, Completed | ◐ Added and Changed on the full page; Completed only in History |
| New/Edit work-item sheet | ✅ New task window (over a scrim) reads facts in the title, keeps a draft; editing is the full page | ✅ New task: 640px window for a new work item (an existing one opens as its full page); a calendar for both dates, how to test, pictures in the description; words in the title are read as facts (`!high`, `tomorrow`, `#Blog`); a draft left behind is kept; pasted lines make a task each | ✅ New task: a 640px window over the page (Ctrl+N, a lane's plus, Shift+Return in the Calendar); reads `!high`, `#Blog`, and a day in the title; the facts as pick lists; the project can be changed; a draft is kept until the app closes; an existing item opens as a page |
| Images on a work item (attach, preview, delete; PNG, JPEG, WebP, GIF kept by the core beside the store) | ◐ attach, paste, drop, open, and delete on the full page; not drawn inside the text | ✅ pictures between the lines of the description and How to test, where they were pasted, dropped, or added with the Image button (a line `![](name)`; the other apps show it as text), also in New task; a click opens one large; deleting one from the text deletes its file, with Undo until the field is left; images the command or an agent attached show at the end within a second; per-project clean-up in a task's menu | ✅ in the text where a line names one, or under Files; pasted, dropped, or chosen, in New task too; one opens large with Delete |
| "Create more" (keep entering tasks) | ✅ | ✅ | ✅ Add another |
| Copy task ID | ✅ panel, menus (⌥⌘C for full commit hash) | ✅ panel and card menu | ✅ panel and card menu |
| Delete task with optional confirmation | ✅ setting "Ask before deleting", with Archive instead in the question; 10 s of Undo after it | ✅ same setting; 10 s of Undo after it | ✅ setting "Ask before deleting", with Archive instead in the question; 10 s of Undo after it |

## 5. Markdown notes editor

| Feature | macOS | Windows | Linux |
|---|---|---|---|
| Live Preview: caret line raw, other lines formatted | ✅ all lines formatted when unfocused | ◐ rendered preview surface when unfocused, the same sizes as the editing view; while editing no line shows its markers, the caret's line included (a code block keeps its two ``` lines in gray, has no panel, and a checkbox shows as `[ ]`) | ✅ marks hidden off the caret line |
| Block/inline subset (headings, lists, quotes, rules, bold, italic, strike, code, links) | ✅ | ✅ | ◐ no nested inline marks; `__bold__` renders as italic; `***`/`___` rules unsupported |
| Clickable checklist toggle | ✅ | ✅ a checkbox in the preview surface; a click on the `[ ]` while editing | ✅ a click ticks it without beginning to edit |
| Clickable links | ✅ in the editor (`.link` attribute, AppKit's own link click; no custom handler) | ◐ preview surface only; http/https/mailto only | ✅ a click opens one, Ctrl+click while the text is edited; http/https/mailto only |
| Fenced code panel + language label + copy button | ✅ one rounded panel per fence | ◐ panel + copy in preview; no panel/copy in edit mode | ❌ dimmed fences, single mono style |
| Syntax highlighting in fences | ✅ 14 grammars, 41 fence aliases | ✅ same 14 grammars, 44 fence aliases | ✅ the same languages and colors as Windows |
| ⌘B / ⌘I wrap selection | ✅ (⌘B bold, ⌘I italic) | ✅ Ctrl+B/I; pressed again in bold or italic text they take it off; with nothing selected they take the word at the caret | ◐ Ctrl+B/I, toggles off when the selection includes the marks; does nothing without a selection (macOS/Windows insert an empty pair) |
| Formatting toolbar on every description field (work item Notes and How to test, the sheet's Description and How to test, the project Description): paragraph, headings 1 to 3, bold, italic, strikethrough, bulleted, numbered, checklist, quote, link, image; More: inline code, code block, rule | ◐ a bar over selected text; no bar over the field | ✅ a `CommandBar` with a shortcut for each (Ctrl+Alt+0 to 3, Ctrl+Shift+X/7/8/9/./K, Ctrl+E); buttons that don't fit fold into More; a link's address is typed in the Link button's box; Image attaches a file to the work item (task panel only) and draws nothing in the text; the fields of the task's full page have no toolbar: selected text brings up a small bar (Bold, Italic, Code, Link, List, Checklist) | ◐ a bar beside selected text: bold, italic, code, link, list, checklist; Ctrl+B and Ctrl+I |
| List keys while editing: Enter starts the next item (numbers count on), Enter on an empty item ends the list, Backspace at the start of a heading, item, or quote removes its marker | ❌ | ✅ also Backspace and Delete step over hidden markers | ◐ Enter starts the next item (numbers count on) and ends the list on an empty one; no Tab to indent |
| Editor grows with text then scrolls | ✅ between min/max heights | ◐ grows in panel; capped with scroll in sheet | ◐ panel: fills the remaining height and scrolls; new-item dialog grows uncapped |

## 6. Home, overview, filters, modules, labels, pins

| Feature | macOS | Windows | Linux |
|---|---|---|---|
| Home reachable from sidebar | ✅ Home in the sidebar and its strip; ⌘0 | ✅ Home nav item | ✅ Home tab |
| Home blocks: overdue, due this week, in progress, projects grid | ✅ late, due today, and waiting for review as Today; Working now; the projects as cards; rows and cards have context menus | ✅ late, due today, and waiting for review as Today; Working now; the projects as cards; rows and cards have context menus | ◐ blocks exist; rows/tiles have no context menus |
| Home as what to do now, across projects: one sentence, what agents finished and wait to have checked (Review), the tasks agents hold with since when and their checklist, Today and Up next, Since yesterday (tasks, prototypes, design pages), a card per project; from the core's one `home` call | ✅ `HomeView.swift`; finish a task from its ring with Undo; drawn again each minute and at midnight | ✅ `HomeView`; finish a task from its ring with Undo; arrows between rows; first frame from the last answer | ✅ `home.rs`; finish a task from its ring or with Ctrl+Return, with Undo; arrows between rows; the times go on each minute and the day at midnight |
| Overview page | ✅ name and summary, Next, the Brief, a progress line by lane whose parts open those tasks, modules with late counts, the designs changed last, the repository | ✅ name and summary, Next (three tasks: late, today, up next), the Brief, a progress line by lane whose parts open those tasks, modules with late counts, the designs changed last, the repository; no labels or completed list (Project settings, Home, and Insights have them) | ✅ name and summary, Next, the Brief, a progress line by lane whose parts open those tasks, modules with late counts, the designs changed last, the repository |
| Project description on the Overview (Markdown, edited in place) | ✅ the first paragraph is the line under the name, the rest the Brief, with Cancel and Save (Undo); saved after a 2 s pause and on leaving the field; while empty, headings to start from and a request to copy for an AI; an agent's text written meanwhile can be had back | ✅ the first paragraph is the line under the name, the rest the Brief, a field in its place with Cancel and Save (Undo); saved after a 2 s pause and on leaving the field; while empty, headings to start from and a request to copy for an AI | ✅ the first paragraph is the line under the name, the rest the Brief, a field in its place with Cancel and Save (Undo); saved after a 2 s pause and on leaving the field; while empty, headings to start from and a request to copy for an AI; a choice when an agent wrote it meanwhile |
| Long project description: cut with a fade and Show all / Show less, no scrolling inside it; lines at most 600 px long | ❌ | ✅ at 400 px; editing shows it whole; kept per project until the app closes | ✅ at 400 px |
| Filters Type/Priority/Labels/Module | ✅ | ✅ a Filter menu with a submenu each, by the project's own columns too, and a second bar with a chip per filter, Add, the count, and Clear; Overdue from an Insights number | ✅ |
| Filter state persistence | ◐ session only; cleared on project/Home change and when a task opens from Home, search, or Overview; kept across tabs | ◐ same as macOS | ◐ session only; also cleared on every tab switch and when opening a List/Home row |
| Active module scope chip with clear | ✅ module chip (no label chip) | ✅ a chip with ✕ in the filter row, like every other filter in use | ✅ pill with ✕ clears it (Filters button also tinted) |
| Display menu: card fields, backlog, density, done window | ✅ | ✅ (+ swimlanes here, not in Settings) | ✅ (+ card glass/solid; no swimlanes anywhere) |
| Board display settings per project | ❌ one global UserDefaults set for every project | ✅ layout, backlog, density, swimlanes, done window, card fields, and card style under `boardPrefs` in `settings.json`; a project with none starts from the previous global value | ❌ one global key=value set for every project |
| Modules tab: cards, progress, editor | ✅ each card lists its next five open tasks, the next due date, and `2 of 6`; written in place; tasks drag between cards and cards into another order; delete with Undo; a list form | ✅ each card lists its next five open tasks, the next due date, and `2 of 6`; written in place; tasks drag between cards and cards change order; finished modules fold; or a list view | ✅ `modules.rs`: each card lists its next five open tasks, the next due date, and `2 of 6`; written in place; tasks drag between cards and cards change order; finished modules fold; or a list view |
| Archive and unarchive modules | ✅ Archived section on Modules; archived modules and their pins are hidden from the sidebar | ❌ | ❌ |
| Module delete confirmation | ✅ no question: the message says its tasks stay and has Undo | ✅ confirms, says its tasks stay, and offers Undo | ✅ no question: it goes at once, the message says its tasks stay and has Undo |
| Labels tab + management (add/rename/recolor/delete) | ✅ a section of Project settings (⌘4 opens it), as on Windows | ✅ a section of Project settings (Ctrl+4 opens it; no page of its own): counts that open Tasks, edited in the row, eight colors, Undo of a delete | ✅ a section of Project settings, as on Windows |
| Pin task/module to sidebar + reorder pins | ✅ drag reorder | ✅ native drag + Move up/down; design pages and prototypes too, on this device only and in the order they were pinned | ◐ Move up/down via context menu only; design pages too, on this device only |
| Progress ring on sidebar modules (Done, then each In Progress lane) | ✅ pinned modules too; numbers in the tooltip | ✅ pinned modules too; numbers in the tooltip | ✅ pinned modules too; numbers in the tooltip |
| Foldable sidebar sections (Pinned/Modules/Labels) | ✅ remembered globally by name | ✅ remembered globally by key; Modules and Labels show only with the Sidebar setting on (off by default) | ❌ sections always expanded |
| Counts on the sidebar's page rows (open and overdue work items, modules, labels; open items per label) | ◐ open tasks, in the late color when one is late; not on Modules, Labels, or each label | ✅ | ✅ |
| Progress by lane in the sidebar (a bar by status, a row per lane that shows that lane in Work Items) | ❌ | ✅ a Lane filter chip in the Work Items header takes it off | ❌ |
| Up next card in the sidebar (the item an agent is working on, else the top To Do item) | ✅ the task an agent works on, else the core's next one; can be turned off | ✅ can be turned off in Settings › Sidebar | ✅ can be turned off in Settings |
| Cycles tab/page/picker/pins | ❌ | ❌ | ❌ (core store CRUD exists, no CLI either; see Appendix A) |

## 7. Search & command palette (⌘K / Ctrl+K)

| Feature | macOS | Windows | Linux |
|---|---|---|---|
| Cross-project search: projects, tasks, modules | ✅ `PaletteSearch.swift`: what is loaded at once, the core's answer for every project under it; 5 a group, 12 in all, then Show all tasks | ✅ core-ranked; what is loaded at once, other projects 40 ms later under it; 5 a group, 12 in all, then Show all tasks (the List with the text as a filter) | ✅ `palette.rs`: the open project's tasks and designs at once, the core's answer for every project under them as Also found |
| Settings reachable from palette | ✅ opens pane, scrolls, highlights row | ✅ opens pane and highlights the card | ✅ opens the group with the row marked |
| Palette command breadth | ✅ navigation, project, page, layout, swimlanes, theme, import and export, connectors, and task actions; status, priority, and module are chosen in the same window | ✅ every command of the app menu that can run now, with its shortcut, plus status, priority, module, pin, and theme; no connector commands | ✅ every command of the app menu that can run now, named for its task or project, and a few more |
| Labels as search results | ✅ after `#` | ✅ after `#` | ✅ opens the List filtered |
| Search prefixes (`>` commands, `#` labels and modules, `@` with an agent) and commands that ask a second thing (Change status lists the lanes) | ❌ | ✅ | ✅ Ctrl+Shift+P opens it with `>` |
| Empty-query project switcher | ✅ all projects + 2 new commands | ✅ the last five things opened + five commands that fit the page (projects are in the switcher, Ctrl+P) | ✅ what was opened last and commands that fit the page (projects are in the switcher, Ctrl+P) |

## 8. Links, commits, history & agent claims

| Feature | macOS | Windows | Linux |
|---|---|---|---|
| Internal links blocks/relates/evidence in GUI | ✅ Add Link sheet (⌘L), Links section, badges, open target, http evidence, remove | ✅ Add Link dialog (Ctrl+L), badges, open target, launch http evidence, remove; on the task's full page a link is picked from a list of tasks, prototypes, and diagrams (a task then asks Relates to, Blocks, or Blocked by), and a typed web address is a link | ✅ Link (Ctrl+L) in the panel and on the full page: tasks as relates to, blocks, or waits for, prototypes, diagrams, and web addresses; open, remove with Undo |
| Blocked chip on board (unfinished blocker) | ✅ board cards only | ✅ board cards only | ✅ board cards only |
| Outside (connector) links shown on a task | ✅ read-only chips; click opens URL (disabled without one), copy ID/URL | ❌ | ❌ CLI (`connections`) |
| Outside links create/disconnect in GUI | ❌ CLI/connector only | ❌ CLI only | ❌ CLI only |
| Commit ID set/view/unlink in GUI | ✅ field with resolve, unlink, copy full hash; Show/Hide Commit Date ⌥⌘D | ◐ the Commit fact in the task panel and on the full page: a list of the last commits of the project's repository, or type an id (resolved by the core); unlink; Undo; no commit date shown | ◐ the Commit fact: the last commits of the project's folder, or type an id; unlink; Undo; no commit date shown |
| Commit details (full `git show`, open on GitHub/GitNav) | ✅ local sheet + external destinations (setting), Open Commit ⌥⌘O | ❌ | ❌ |
| History tab per task | ✅ actor + sync outcome (applied/older/refused) | ✅ actor with its mark + relative time; filter by actor | ◐ in words with who made each change, and when; no outcome, no filter by actor |
| Restore a single history change in GUI | ✅ in the panel and on the full page | ◐ Restore on an Activity entry of the task's full page sets its field back to what that entry made it (`t<seq>`); no project-level (`e<seq>`) | ◐ Restore on an entry, with Undo; no project-level (`e<seq>`) |
| Archive/restore task + archived-items view | ✅ `ArchivePage.swift` (⌥⌘P, sidebar, menu, ⌘K): the same one list, with a filter, search, several rows at once, Open for reading, and Undo | ✅ the Archive page (sidebar, app menu, command bar): tasks, design pages, prototypes, and projects of all projects in one list, with a filter, search, several rows at once, Open for reading, and Undo | ✅ the Archive page (sidebar, app menu, command bar): tasks, design pages, prototypes, and projects of all projects in one list, with a filter, search, several rows at once, Open for reading, and Undo |
| Delete archived task for good | ✅ always confirms; a project asks for its key | ✅ always confirms; a project asks for its key | ✅ always confirms; a project asks for its key |
| Who made and who finished a work item, with the agent's mark | ❌ CLI (`created_by`, `completed_by`; `tasks --created-by`, `--completed-by`) | ◐ the Board card, the panel's and the full page's History; Display switch "Made by". The provider's own logo for Claude, OpenAI, Gemini, Antigravity, Cursor, OpenCode, and Mistral, letter tiles for the others; not in Filters, Home, or the other views yet | ◐ the Board card says "by claude" (a Display switch), History says who made each change; no logos or letter tiles |
| Agent chip / held-by display | ✅ card, row, panel (blocked highlighted on card/row) | ✅ card, row, panel | ✅ card, row, panel |
| Approve or send back a task that waits in review | ✅ on the task's full page | ✅ a box on the task's full page: who finished it, Approve (to Done) and Send back (a dated note in the description, back to In Progress), both with Undo | ✅ a box on the task's full page: who finished it, Approve, and Send back (a dated note, back to In Progress), both with Undo |
| Release a held task from GUI | ✅ panel, menus, palette, ⌥⌘L | ✅ panel, menus, palette, Ctrl+Alt+L | ✅ panel button and card menu |
| Claim a task / set yourself Working or Blocked in GUI | ❌ by design (apps never claim) | ❌ by design | ❌ by design |

## 9. Settings, appearance, themes & app icon

| Feature | macOS | Windows | Linux |
|---|---|---|---|
| Settings window with panes + search jump-to-setting | ✅ a window of its own, 880×700 (resizable, Esc clears the search, then closes): General, Appearance, Tasks, Agents, Connectors, Data, About; ⌘F search, ⌘K handoff, scroll + highlight | ✅ a page of the main window in six groups (General, Appearance, Tasks, Agents, Data, About; no Connectors), Esc clears the search then closes it, Ctrl+F search, Ctrl+K handoff | ✅ `settings.rs`: a page over the open one, six groups, Ctrl+F |
| Appearance system/light/dark + accent choice | ✅ follows system accent option | ✅ accent from the open project's color by default, or Windows' accent, or one of nine; never a button's fill | ✅ three cards; the accent is the project's color, the desktop's, or one of nine |
| Animations on or off in Settings | ✅ Settings › Appearance; also off with Reduce motion | ✅ Settings › Appearance › Animations; Windows' Animation effects setting and high contrast turn them off too | ✅ Settings; the desktop's setting turns them off too |
| Text size: everything larger or smaller | ◐ 80 to 150 % with ⌘+ and ⌘−, ⌘ and the wheel (not on Design, where it zooms), View, ⌘K, and Settings › Appearance; sheets and the Settings window keep their size; written without a Mac at hand | ✅ 80 to 150 % with Ctrl + and Ctrl −, Ctrl and the wheel (not on Timeline and Design, where it zooms), View in the app menu, Ctrl K, and Settings › Appearance; kept after a restart | ✅ The same as Windows, with Ctrl + and Ctrl −; not tried on a screen yet |
| Global interface style (glass vs solid everywhere) | ✅ Liquid Glass / Solid setting | ◐ experimental "tinted search and menus" toggle only | ◐ translucent CSS on board cards only |
| Card glass/solid style | ✅ own setting, real glass effect | ◐ "Glass" is a translucent brush in dark mode only; light cards opaque white (no AcrylicBrush used) | ◐ Display menu picker; board cards only, Home blocks stay solid |
| Per-project theme editor (≤3 colors, Auto/Light/Dark, intensity, grain) | ✅ Arc-style dot field, live preview, saves on close | ✅ a panel beside the sidebar: named palettes, Strength and Grain sliders, Show in, Reset; Strength 0 draws no colour | ✅ the Windows panel: palettes by name, Strength and Grain sliders, Show in, Reset |
| Theme tint scope (window+sidebar / sidebar only / off) | ✅ | ✅ | ✅ in the theme panel and Settings |
| App icon picker, 10 styles × light/dark look | ✅ live Dock icon; Finder icon updates at next build | ❌ on purpose: always the Tavlane logo | ◐ the Tavlane logo in its two looks |
| Open at launch (Home or last project) | ✅ | ✅ | ✅ |
| Settings storage | ✅ UserDefaults | ✅ `settings.json` beside the store | ✅ key=value file in XDG config |

## 10. Import, export & backup

| Feature | macOS | Windows | Linux |
|---|---|---|---|
| Export all data to JSON | ✅ ⇧⌘E | ✅ Ctrl+Shift+E | ✅ Ctrl+Shift+E |
| Export one project | ✅ Project menu | ✅ Project menu | ✅ Project menu |
| Import with Merge / Replace All | ✅ mode alert, summary alert | ✅ mode dialog, summary dialog | ✅ confirm dialog (merge default); Replace writes a safety backup first; summary in a generic message dialog |
| Import older export versions (v1–13) | ✅ same core importer | ✅ | ✅ |
| Automatic daily backup, keep newest 14, Back Up Now | ✅ launch check + Data pane | ✅ hourly timer + Data pane button | ✅ also Back up now, Show backups, and a switch |
| Open data file / backups folder in file manager | ✅ "Show in Finder" | ✅ Explorer select/open | ✅ |

## 11. Connectors

| Feature | macOS | Windows | Linux |
|---|---|---|---|
| Connector management GUI (install, fields, secrets, permissions, schedule, test, actions, log, run/stop, reset) | ✅ Settings › Connectors, full manifest-field rendering | ❌ CLI (`bin\tavlane.exe connector …`) | ❌ CLI (`tavlane connector …`) |
| Per-project connector enable + settings | ✅ in Project Settings | ❌ CLI (`connector enable/set … --project`) | ❌ CLI (`connector enable/set … --project`) |
| Scheduler runs while the app is open | ✅ in-process hub, 1s generation poll | ❌ run `connector serve` separately | ❌ run `connector serve` separately |
| Attention indicator outside Settings | ✅ puzzle button appears in the bottom bar while a connector needs attention | ❌ | ❌ |
| Run All Connectors from menu/palette | ✅ ⌥⌘R | ❌ CLI (`connector run ID` each, or `connector serve`) | ❌ CLI (`connector run ID` each, or `connector serve`) |
| Connector questions (e.g. S3 Sync's Send or Discard after rejoining) | ✅ dialog over the window with Decide Later, and on the connector's row | ❌ CLI (`connector run ID` prints it; `--action` answers) | ❌ CLI (`connector run ID` prints it; `--action` answers) |

## 12. Keyboard, menus, platform & agent entry points

| Feature | macOS | Windows | Linux |
|---|---|---|---|
| Menu bar with the full command set | ✅ App/Edit/File/Project/View/Task menus | ✅ no bar: one app menu (its button, or Alt alone) with File/Edit/View/Go/Project/Task as submenus and the app's own commands under them, each with its icon; a command that can do nothing now is not shown (no Swimlanes item: Display menu only) | ◐ one app menu (its button, or F10) with File/View/Go/Project/Task as submenus; the commands of screens Linux doesn't have yet are missing |
| Keyboard Shortcuts help | ❌ | ✅ Ctrl+/ dialog renders the command table | ❌ |
| Shortcut on every menu/context action | ◐ 5 menu items have none (Delete Project, Archive Task, Delete Task, Look Around with Sample Tasks, Check for Updates); context-menu actions have none | ◐ 8 menu commands have none (Exit, Archive, Delete Project, Archive Task, Delete Task, Agents guide, Check for Updates, About); context-menu actions have none | ◐ limited global set (Ctrl+0, Ctrl+,, Ctrl+Shift+I/E, Esc, …; no tab, lane-create, or module shortcuts) |
| Live reload when CLI/agent writes externally | ✅ 1s `data_version` poll; skips during a drag, inline rename, or New Project form; panel merges edits | ✅ same poll, same skips; panel protects unsaved text | ✅ 1 s poll; only what changed is drawn again, and a field that is typed in is kept |
| CLI available from shipped install | ✅ app binary itself, via `Contents/Helpers/tavlane` symlink | ◐ separate `bin\tavlane.exe`; GUI ignores its own argv | ✅ same binary: any argument runs the CLI |
| MCP server (`tavlane mcp`) | ✅ same binary; Settings › Agents copies the set-up for nine tools, tests each, and says which agent used it last | ✅ `bin\tavlane.exe mcp`; Settings › Agents copies the set-up for Claude Code (Windows and WSL), Codex, Gemini CLI, and an `mcp.json`, tests each of them, and says which agent used it last | ✅ same binary |
| Sync feed `changes` / `apply` / `batch` | ❌ GUI · ✅ CLI | ❌ GUI · ✅ CLI | ❌ GUI · ✅ CLI |
| Install `tavlane` on PATH from inside the app | ✅ Settings › Agents makes and removes a link in `~/.local/bin` | ✅ Settings › Agents installs and removes it (user PATH) | ✅ a link in `~/.local/bin`; says so when that is not on the PATH |
| App updates | ◐ Tavlane › Check for Updates… and a daily check at launch (Settings › General); a card in the sidebar with Download, progress, Cancel, and Restart; checks the SHA-256 of `Tavlane.dmg`, but this repository's releases carry a DMG only when `MAC_RELEASE` is set | ✅ Help › Check for Updates…, a check at every launch and every hour while open (Settings › General); downloads the zip from GitHub releases, checks its SHA-256, replaces the app folder and restarts; progress and cancel | ✅ Settings and Ctrl+K, a daily check at launch; a card in the sidebar with Download, a moving line, and Restart; downloads the archive, checks its SHA-256, and replaces its own binary (release builds on x86-64; no percentage or cancel); a copy from the .deb leaves updates to apt |
| Messages: one short line with one action (Undo, Review, Try again), never over work as a dialog; an update is a card of its own | ✅ `Toasts.swift`: bottom centre, one at a time, 5 s, an error stays with its technical text behind Details; the update card is over the sidebar's bottom icons; Import and Export still answer with an alert, and no key moves to a message | ✅ `ToastHost`: bottom centre of the page, one at a time, 5 s, an error stays with its technical text behind Details; the update card is over the sidebar's bottom icons (Download, a thin line, Restart; Later or not until the next launch); F6 and Esc, read by Narrator | ✅ the same rules: bottom centre of the page, one at a time, 5 s, an error stays with its technical text behind Details; F6 goes to it, Escape closes it |
| You and an agent changed the same text of a task: both are shown and one is picked, nothing is written over | ✅ the same question, one at a time (`Saves.swift`) | ✅ title, description, and how to test; the core's `save_task_edit` | ✅ the same question, one after the other, for the brief of a project too; "Keep theirs" has an Undo that writes mine after all |

## 13. Canvas

| Feature | macOS | Windows | Linux |
|---|---|---|---|
| Canvases: boards of nodes and arrows in a project (shapes, text, tables, images, groups, work items, prototypes), listed, read, made, changed, ordered, archived, and restored | ✅ the pages of Design (⌘5), which opens on the page it was on: a page menu to switch, make, rename, duplicate, reorder, and archive them; the sidebar's row counts them; a message shows what an agent added. Archived ones come back with Undo or the command until the Archive page shows them | ✅ the pages of the Design tab (Ctrl+5), which opens on the page it was on: a page menu with each page's item count to switch, make, rename, duplicate, reorder, archive, restore, and delete them; the sidebar's row counts them; an agent's change shows within a second, with a message that shows what it added | ✅ the pages of Design (Ctrl+5): a page menu to switch, make, rename, duplicate, reorder, and archive them; archived ones come back with the command until the Archive page shows them |
| A canvas drawn in the page: shapes, text, tables, images, groups, work items, prototypes, and arrows with labels; pan, zoom, Fit | ✅ one drawing; only what is in view is drawn; two fingers, Space, or the middle button move it, pinch or ⌘ and the wheel zoom 10 to 400 % (+, -, a menu with Fit); each page keeps its place until the app closes | ✅ drawn with the app's own elements, no web view; only what is in view has elements; diagrams and prototypes are frames with their names above them; pan with the wheel, Space, or the middle button, zoom 10 to 400 % (Ctrl+wheel, +, -, a menu with Fit), each page keeps its place | ✅ one drawing; only what is in view is drawn; pan with the wheel, Space, or the middle button, zoom 10 to 400 % (Ctrl+wheel, pinch, +, -, a menu with Fit); each page keeps its place until the app closes |
| Search finds canvases by their name and by the text in them | ❌ | ✅ Ctrl K, in the Design group; opens the page in its project | ✅ |
| Editing a canvas: add a box, text, table, group, or image; move, resize, connect with an arrow, edit text, color, shape, align, group, duplicate, delete; Undo and Redo; paste a picture or text; move to another page | ✅ a tool bar (V R D T A E I), guides that line frames up, handles to draw arrows from, arrows that add the next step, a bar beside what is chosen, a diagram opened in place, frames dragged or sent to another page with Undo, files dropped on the page; every edit is one operation by id; shapes change kind or stand for a task, relations have their ends; a table is edited as lines of text; a page saved as a picture | ◐ a tool bar (V R T A E I), guides that line frames up, handles to draw arrows from, a bar beside what is chosen, a diagram opened in place, frames dragged or sent to another page with Undo, files dropped on the page; every edit is one operation by id, so an agent's edit of another node is kept; typing writes in the chosen shape, Ctrl+Enter and Tab add the next box, a shape can change kind (step, choice, start or end, circle, text) and stand for a task, a page can be saved as a picture, a relation has its ends (one, many); a table is edited as lines of text (`id uuid pk`), a relation joins tables and not their rows, no menu bar items for these keys; written without the app on screen | ✅ tools (V R D T A E I), next steps by an arrow beside a shape or Ctrl+arrow, a step into an arrow, guides, a bar beside what is chosen, Undo that glides back, frames dragged to another page |
| Mermaid text (flowchart, erDiagram) taken in as real nodes and arrows, laid out by the core | ✅ pasted or dropped it becomes a diagram, in the open one when that is empty, and Copy as Mermaid gives it back | ✅ pasted or dropped on a page it becomes a diagram, in the open one when that is empty, with Undo, and Copy as Mermaid gives a diagram or the whole page back as text; another kind of Mermaid is kept as a note and a message says so | ✅ pasted or dropped it becomes a diagram, and Copy as Mermaid gives it back |
| Hand off: a task, a project, or a diagram as one Markdown text for any AI, with its parts to turn on and off and their size in words | ✅ ⇧⌘H, the task panel and page | ✅ Hand off on the task's page, Ctrl+Shift+H for the selected task, the open diagram, or the project: Copy context, Copy command | ✅ Hand off on the task's panel and page and on a design page; Ctrl+Shift+H for the selected task, the open design page, or the project |
| Hand off: a canvas or one diagram on it as text to build from (outline, tables as Markdown, flows as Mermaid, open comments, work items) | ✅ Hand off in the page's bar and on a diagram or a prototype's frame; ⇧⌘H | ✅ Hand off in the page's bar, on a diagram, and on a prototype's frame | ✅ Hand off in the page's bar and on a diagram or a prototype's frame |
| Comments on a canvas: on a node, an arrow, a spot, or the whole canvas; open until resolved, with a reply; agents read the open ones with what each is on | ✅ a Comments panel beside the page, on what is chosen, a right-clicked spot, or the page; Resolve with Undo, Reopen, and markers with a count | ◐ a Comments panel beside the canvas (write one on the selected frame or node, on a right-clicked spot, or on the page; Resolve, Reopen, Show, Show resolved), a marker with the count on what has open comments, and the open count on the bar's button and through the sidebar's row; a comment is plain text here, not formatted Markdown, and one on an arrow is written by an agent or the command only | ✅ a Comments panel beside the page, on what is chosen, a right-clicked spot, or the page; Resolve with Undo, Reopen, and markers with a count |
## 14. Prototypes

Clickable HTML pages an agent writes into a project, to agree on how something works before it is
built. The core keeps them (`core/src/prototype.rs`), so the command and MCP have them everywhere.

| Feature | macOS | Windows | Linux |
|---|---|---|---|
| A project's prototypes with state, version, and open comments | ✅ frames on Design's pages with a picture of the page as it was last opened (a cache), and the Add prototype window (⌘6), which makes one from a folder or pasted HTML | ✅ frames on Design's pages with a picture of the page as it was last opened (a cache); the Add prototype window (Ctrl+6) lists them all, the ones on no page first, and makes one from a folder or pasted HTML | ✅ frames on Design's pages with a picture of the page as it was last opened (a cache), and the Add prototype window (Ctrl+6), which makes one from a folder or pasted HTML |
| A prototype runs inside the app, shut in: its own address and stored data, no network, no new windows, downloads, or permissions | ✅ one WKWebView, made on the first open and closed a minute after the viewer is left; its own address, a filter that blocks every other one, and stored data that is gone when it closes | ✅ WebView2, made on the first open, one reused for all, suspended off the page and closed a minute after it is left | ✅ WebKitGTK, loaded only when a prototype opens and never linked to; closed a minute after it is left. Without it on the computer: the saved picture, Code, comments, and versions, and a line that names the package |
| Prototype toolbar: Reload, Desktop / Tablet / Phone width, Preview and Code (the version's files, read-only, in the syntax colors) | ✅ the same; Copy on a file | ✅ a page wider than the stage is drawn smaller and says so ("1280 px at 66%"); also says when a newer version is here, with Show and Compare, and what the page was refused; Copy on a file | ✅ the same; Copy on a file |
| ⌘K / Ctrl+K finds prototypes of every project by name or id | ✅ | ✅ | ✅ |
| Prototype comments: comment mode marks an element of the page for a comment, a list beside the page with resolve and reopen and the agent's reply | ✅ numbered pins in the page, C or Comment, Tab and Return with the keyboard, a list with Resolve (Undo), Reopen, and the agent's reply; Ask for these changes copies the hand-off | ✅ numbered pins in the page (Comment or C, also with the keyboard alone), and Ask for these changes copies the hand-off and sets Draft | ✅ numbered pins in the page (Comment or C, also with the keyboard alone), and Ask for these changes copies the hand-off and sets Draft |
| Prototype state (Draft, In review, Approved; only the app approves) and versions (the last 20, any of them shown again) | ✅ Approve and Reopen in the bar, and the state's menu; the versions menu, Compare when a newer one comes, and Use this one with Undo | ✅ Approve and Reopen in the bar, and the state's menu; an older version says so, with Back and Use this one (it becomes the newest, with Undo) | ✅ Approve and Reopen in the bar, and the state's menu; an older version says so, with Back and Use this one (with Undo) |
| JavaScript errors of a prototype's last run: a marker on its page, and agents read them | ✅ also files that did not load | ✅ also files that did not load | ✅ also files that did not load |
| Prototype tweaks: the knobs of its `tweaks.json` (number, color, switch, choice) move the running page; where they are left is saved and agents read it | ✅ Adjust, in the side column | ✅ Adjust, in the side column | ✅ Adjust, in the side column |
| Prototype variants: up to three takes (A, B, C) on a version, switched on the page, one picked to go on with | ✅ Option A, B, C; approving one, or asking for changes, picks it | ✅ Option A, B, C; approving one, or asking for changes to it, picks it | ✅ Option A, B, C; approving one, or asking for changes to it, picks it |
| Prototype hand-off: the approved version's files, picked variant, tweak values, comments, and work item in one call for the agent that builds it | ✅ Hand off in the bar; ⇧⌘H | ✅ Hand off in the bar: the text for an AI, which names the command that gives the approved version whole | ✅ Hand off in the bar: the text for an AI, which names the command that gives the approved version whole |
| Prototype extras: Save as zip, Show folder, Open in browser, New work item from this, Clear the page's stored data, and Settings › Clear prototype data | ◐ Save a copy (a folder, not a zip), Show folder, Open in browser, New task from this; nothing is stored, so there is nothing to clear | ✅ | ◐ Save a copy (a folder, not a zip), Show folder, New task from this; what a page stores is never written to disk, so there is nothing to clear. Not Open in browser: nothing holds the page in there |
| Prototype linked to a work item | ◐ under More in the viewer; the task's Links don't show it | ✅ set on the prototype's page; the work item's Links show it and open it | ✅ under More in the viewer; the task's Links show it and open it |

## Appendix A — Core capabilities with no (or CLI-only) GUI surface

These live in `core/`; except where noted they work identically through the CLI/MCP
binary on all three platforms, and the GUIs above simply don't expose them.

- **Cycles:** full CRUD on the store (`cycles`, `create_cycle`, `update_cycle`,
  `delete_cycle`), reachable through UniFFI and the FFI dispatch only — **no CLI command
  or MCP tool**, and no GUI calls them (Windows has wrappers, unused). Task `cycle_id` and
  cycle pins are stored; cycle writes enter the change feed, round-trip through
  export/import/apply, and `e<seq>` changes can be restored. Cycle names are not indexed
  by `search.rs`.
- **Canvases:** `core/src/canvas/` (tables `canvas`, `canvas_change`, `canvas_comment`): documents in the
  JSON Canvas shape, checked and saved whole, nodes without a position placed by the core, History as
  operations, images once per project by content, comments that are open until resolved, Mermaid
  flowchart and erDiagram text read into nodes, and the hand-off of a canvas as text (`canvas_handoff`,
  on the command and MCP only). MCP tools and `tavlane canvas…` commands on every
  platform; the FFI dispatch has one `canvas` call for the apps. Canvases travel in the export file (v17,
  without images and History) and are **not** in the sync feed; connectors cannot call the canvas tools.
- **Sync feed:** `changes` (with `--follow`, `--connector`), `apply`, hybrid clocks and
  per-field last-writer-wins are `pub(crate)` in the core — CLI and connectors only. GUIs
  instead poll `data_version()` once a second.
- **Batch:** `tavlane batch` (one transaction, `$N.field` references) — CLI/connector only.
  MCP has `update_tasks` (many edits, one transaction) and `create_tasks`.
- **Small answers for agents:** `list_tasks` pages over MCP (`limit`, `offset`, `total`),
  `get_task` leaves History out unless asked, writes answer with what changed, and
  `claim_task` with a project picks and claims the top To Do item — CLI/MCP only.
- **Agent-only tools:** `claim_task`, `set_agent_session` (Working/Blocked). No shipped GUI
  calls them: macOS uses `claim_task` only in seed data and never calls
  `set_agent_session`; Windows uses `ClaimTask` in seed data and `SetAgentSession` in tests
  only; Linux calls neither (only `release_task`).
- **Connector permissions model:** `read/write-tasks/links/create/delete/apply` are enforced
  for running connectors by `core/src/connector/guard.rs`; the declared `network` permission
  is shown at install time but explicitly unenforced, and `set_project_repository` maps to
  no permission (connectors can never call it).
- **Store methods present on bridges but unused by GUIs** (non-test call sites):
  - all three: the cycle methods; `search_tasks` (tasks-only search); `create_project` (GUIs use
    `create_project_from`; macOS calls it only in seed data).
  - macOS: `set_outside_state`, `disconnect_task`, `outside_link`,
    `connector_state`, `set_connector_state`; `connect_task` only in connector checks.
  - Windows, not wrapped in C#: `save_project_settings` (atomic), and the
    seven outside-link and connector-state methods (`outside_links`, `outside_link`,
    `connect_task`, `set_outside_state`, `disconnect_task`, `connector_state`,
    `set_connector_state`). Wrapped but unused: cycles, `SearchTasks`, `CreateProject`.
  - Linux: outside links and connector state, cycles, `create_project`,
    `save_project_settings`, `suggest_project_key`, `rename_project`, repository and commit.
- **FFI gaps:** the dispatch lacks `commit_details` and `resolve_commit`, and the connector hub (`connector/app.rs`) is
  UniFFI-only: commit details and connectors on Windows need an ABI addition.

## Appendix B — Corrections to `windows/PARITY.md` (verified against source)

`windows/PARITY.md` is materially stale. Claims found wrong in the current code:

1. Export format is **v14** (`transfer.rs`). Older versions still import.
2. Default window size is **1320×840 scaled** to the display (min 800×560); PARITY gives only the macOS 1280×800 and implies Windows matches.
3. There is **no F11/fullscreen toggle** (PARITY §2.4 Windows column); the app only reacts if the presenter is already fullscreen.
4. Store errors surface as a closable **InfoBar**, not a ContentDialog (§2.10 wrong).
5. Pinned-row reorder is native drag on `Button` rows plus Move menu items, **not a ListView**.
6. Sidebar section folding is **one global set** for all projects; PARITY §3.5's "remembered for every project" is ambiguous and reads as per project.
7. The pager commits at **>30%** progress or on flick; the 45% in PARITY §3.6 is the macOS column, so Windows' threshold is undocumented.
8. Projects reorder in the project switcher (drag, Alt with Up or Down, the project menu); there is no Manage Projects dialog (OB-70).
9. New project is a page over the open one (OB-69), not a page of the sidebar: nothing pages to it past the last project.
10. The theme panel's palettes are three named tabs (Bright, Soft, Gray), and "No colour" is always there (OB-51).
11. Page-header icon-click and name-double-click rename are **not wired** there. The sidebar header has the icon click; its name is a button that opens the project list, and Rename is in the project menu.
12. Overview's numbers are the progress line's legend (tasks by lane) in place of stat tiles; it has no labels (they are in Project settings).
13. Lanes are one width, **268 px** (OB-49).
14. Card titles wrap to **3 lines** (OB-49).
15. Board landing glide is **185ms** in code, not 0.17s (cosmetic).
16. List rows show the **first** label, not 2; double-click opens the task's full page, it does not rename.
17. The due date is a list with Today, Tomorrow, and a month beside it; typed words work as well (OB-50).
18. Checklist click-toggle and link activation work only in the **unfocused preview surface**; in edit mode they are inert, and tapping preview to edit places the caret at the end.
19. "**Every action has a menu item and a shortcut**" is false: 7 menu commands have no shortcut, and all context-menu-only actions have none (§17 wrong).
20. The store-failure text is "Your data could not be opened.", not "Can't Open Your Data" (cosmetic).
21. Undocumented but present: swimlanes board, internal item links with blocked chip (Ctrl+L), mouse XButton project switching, `APP_PICK_FILE` test hook, notes-editor undo/redo (Ctrl+Z/Y), the Help menu (Keyboard Shortcuts, Agents guide, About; §17 lists only File, View, Project, Task). (Palette Settings results and the Ctrl+Shift+P alias *are* documented, in §16.8 and §17.) Undocumented and absent: connectors UI, outside links, cycles UI, repository/commit UI, history restore, atomic project-settings save.

## Appendix C — Platform-only features (no equivalent to compare)

- **macOS:** Liquid Glass material system with macOS 15 fallback (`Theme.swift`); Dock icon
  restyled at runtime in the chosen style/look; traffic lights repositioned to toolbar
  height and hidden with the sidebar; sidebar peek with 350ms grace; AppKit menus as
  fallback when SwiftUI sidebar context menus don't appear; Show in Finder for the data
  file, backups, and connector folders.
- **Windows:** Mica backdrop with theme wash/gradient/grain layering; separate Settings
  *window* (NavigationView) instead of a pane; Keyboard Shortcuts dialog (Ctrl+/); "tinted
  search and menus" experimental overlay tinting; runtime-generated multi-size `.ico` app
  icon; Settings buttons that copy `claude mcp add` commands for Windows and WSL; PATH
  install toggle; honours the Windows Animations setting and High Contrast; notes editor
  with its own 200-step undo/redo and plain-text paste; per-project board display settings
  (`boardPrefs` in `settings.json`); priority icons fade to neutral gray on done items;
  `AutomationId`s on nearly every interactive element (not the Add Link dialog's fields)
  driving the WinApp UI tests.
- **Linux:** compact mode under 1100px (panel replaces sidebar, Home stacks) for tiling
  compositors; Cairo-drawn 16px-grid UI icons with no icon-theme dependency (project
  symbols on a 256 grid from Phosphor paths); bundled Inter font registered process-only
  via fontconfig; `GSK_RENDERER=cairo` default with measured rationale; `ob-` CSS class
  namespacing so desktop themes can't restyle the app; first-run hicolor icon installation
  and a rootless `install.sh` (binary + desktop entry).
- **All platforms (by design):** no collaborators/members, no notifications,
  no widgets — the apps are local-first and single-user.
