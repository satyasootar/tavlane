# The Store listing

The texts to paste into Partner Center. They say only what the app does; check them again before each big release.

**Name:** Tavlane

**Short description:** Plan your projects on your own computer, and let your AI tools work on the same board.

**Description**

Tavlane is a project manager for one person and their AI tools. Your tasks, designs, and prototypes are in one
place on your own computer. There is no account and no subscription.

See the same tasks as a board, a list, a table, a calendar, or a timeline. Drag a card to another column, a bar along
the timeline, or a task onto a day. Write notes with headings, checklists, code, and pictures, and keep a separate
checklist for how to test each task.

If you use an AI coding tool that supports the Model Context Protocol, connect it: it can take a task, work on it, and
finish it. The board shows who is working on what, and each change is in the task's history with the name of who made it.
Tavlane contains no AI itself, and works just as well without one.

Draw a flow or a data model on a design page, and keep small clickable prototypes beside it. Comment on them, tune them,
and approve the version to build.

Tavlane is free and open source, under the MIT License.

**Features** (one a line)

- Board, List, Table, Calendar, and Timeline views of the same tasks
- Modules, labels, priorities, start and due dates
- Notes with checklists, code, and pictures
- A How to test checklist on every task
- AI tools can claim, change, and finish tasks through the built-in MCP server
- Diagrams and clickable prototypes beside your tasks
- Home: what is late, due today, and waiting for you, across all projects
- A theme for every project, light and dark
- Search and every command from the keyboard with Ctrl+K
- Export, import, and a daily backup, all on your computer

**Search terms** (seven at most): project manager, kanban board, task list, to do, timeline, developer tools, MCP

**Category:** Productivity. **Price:** free. **Age rating:** no violence, no user-to-user contact, no purchases, no
location, no personal information collected. The app opens links the user puts in in their browser.

**Privacy policy:** the site's `/privacy` once it is live; until then
<https://github.com/satyasootar/tavlane/blob/main/PRIVACY.md>

**Support:** <https://github.com/satyasootar/tavlane/issues>

**Why it needs `runFullTrust`**

Tavlane is a classic desktop app (WinUI 3 on the Windows App SDK). It opens project folders the user chooses anywhere
on the computer, runs the user's own Git to read a commit, and comes with a command line tool, `tavlane`, that the user's
terminals and AI tools start. These need the rights of a normal desktop program. It asks for no administrator rights.

**Notes for the reviewer**

No account or sign-in is needed. For projects to look at: open the app menu (the button at the top left of the page) or press
Ctrl+K on the first start, and choose the sample projects. The app works offline. `tavlane help` in a terminal shows the
command. The data is in the `Tavlane` folder in the user's own folder.

**Screenshots:** at least four, PNG, 1366 x 768 or larger, with the sample projects only: Board with the task panel, Home,
Timeline, a design page, a prototype. No real project names or paths, and no picture whose subject is another company's logo.
