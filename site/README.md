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
- `src/components/Shader.tsx` draws the flowing glass (WebGL) of the theme section, and a cloud (look 2) that no section uses now; `Figure.tsx` draws 3D figures (three.js) that no section uses now either, so neither is in the build.
- `src/components/CanvasStage.tsx` is the canvas with a flow, an ER diagram, and a prototype to drag around.
- `src/components/ThemeStage.tsx` is the app's theme editor over a scene of glass; it sets the page's colors (`src/lib/color.ts`).
- `src/components/Lifecycle.tsx` is one ticket from written to done.
- `src/components/Bento.tsx` is the grid of five tiles. It is built with the parts of the Stageshow kit it needs
  (`src/stageshow/`, MIT, copied as they are: change the tiles, not the kit).
- `src/components/Looks.tsx` is the Home, task, and Design pages of A look around.
- `src/components/DataStack.tsx` is the data file, opened into what it holds.
- `src/components/AgentIcon.tsx` has the marks of Claude, OpenAI, and Gemini.

The page says what the app's README says. When one changes (a download's name, a requirement, a command),
change the other.
