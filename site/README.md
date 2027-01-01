# Tavlane's site

The landing page: Vite, React, and Tailwind. It has no pictures of the app: the board, the views, and the Home, task, and Design pages are drawn in code.

```sh
npm install
npm run dev      # http://localhost:5173
npm run build    # writes dist/, with relative paths, so it can be served from any folder
```

- `src/App.tsx` is the page, top to bottom, and `src/index.css` its styles.
- `src/components/LiveBoard.tsx` is the working window in the hero: the sidebar, search, the agents' pointers, and the loop in which
  they take tasks, tick steps, and finish them. `BoardTasks.tsx` is its Tasks page with the five views, `BoardPages.tsx` the other
  pages and the task panel, `BoardParts.tsx` what they share, and `Composer.tsx` New task, which writes by itself until someone uses the window.
- `src/lib/board.ts` has every rule of that window without any drawing: what a move, a claim, or an approval does, and what an agent
  does next. Check it with `node --experimental-strip-types src/lib/board.test.ts`. The projects, with their tasks and themes, are in
  `src/lib/projects.ts`. Nothing is saved: a reload starts over.
- `src/components/Figure.tsx` draws 3D figures (three.js) that no section uses now, so it is not in the build.
- `src/components/CanvasStage.tsx` is the canvas with a flow, an ER diagram, and a prototype to drag around.
- `src/components/ThemeStage.tsx` is the three projects' windows, each in its theme, and the app's theme editor; it sets the page's colors (`src/lib/color.ts`).
- `src/components/Bento.tsx` is the grid of five tiles. It is built with the parts of the Stageshow kit it needs
  (`src/stageshow/`, MIT, copied as they are: change the tiles, not the kit).
- `src/components/Looks.tsx` is the Home, task, and Design pages of A look around.
- `src/components/AgentIcon.tsx` has the marks of Claude, OpenAI, and Gemini.

- `docs.html` is the docs page and `privacy.html` the privacy text: plain HTML with a stylesheet of its own (`src/docs.css`,
  `src/privacy.css`), no React. `src/docs.ts` adds Copy, the links on headings, and the marker in the contents.
  `markdown.ts` makes `/docs.md` (what Copy page copies) from `docs.html` as the site is built, and `/llms.txt`; what has
  `data-page-only` is left out of it. Keep to the plain tags it reads: headings, p, pre, lists, and tables.

The footer's marks are in `SOCIAL` in `src/App.tsx`: one without an address is drawn and is no link.

The page says what the app's README says, in fewer words: a heading and a picture, no text under the boxes. When one changes (a download's name, a requirement, a command),
change the other.
