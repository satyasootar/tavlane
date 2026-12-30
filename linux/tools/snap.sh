#!/bin/sh
# Takes a picture of every page, light and dark, with the sample data, on a screen of its own:
#   linux/tools/snap.sh [folder for the pictures]     (default /tmp/tavlane-shots)
# Needs a built `tavlane` (TAVLANE=path, else target/debug/tavlane), and xvfb and imagemagick.
# The store and the settings are new ones in a temporary folder: the real ones are never read.
set -eu
cd "$(dirname "$0")/.."
app="${TAVLANE:-${CARGO_TARGET_DIR:-target}/debug/tavlane}"
out="${1:-/tmp/tavlane-shots}"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
mkdir -p "$out"
export TAVLANE_STORE="$work/store.sqlite" XDG_CONFIG_HOME="$work/config" XDG_DATA_HOME="$work/data" XDG_CACHE_HOME="$work/cache"
# The app makes the store; the command only opens one that is there.
xvfb-run -a sh -c '"$1" & p=$!; for i in 1 2 3 4 5 6 7 8 9 10; do [ -s "$TAVLANE_STORE" ] && break; sleep 0.5; done; sleep 0.5; kill $p' - "$app" >/dev/null 2>&1 || true
mkdir "$work/none" && cp "$TAVLANE_STORE"* "$work/none/"
"$app" import ../samples/sample-data.json >/dev/null
# One task with everything a task can have, and one an agent finished.
export TAVLANE_ACTOR=claude
"$app" edit OB-7 --start 2026-11-10 --notes "Short **bold** text, *italic*, \`code\`, and a [link](https://example.com).

- [x] A box that is ticked
- [ ] One that is not
- A point

> A quote

### A heading

\`\`\`rust
let lane = Some(\"Review\"); // the name
\`\`\`" --how-to-test "- [x] Export a file
- [ ] Import it with Merge" >/dev/null
"$app" link OB-7 blocks OB-8 >/dev/null
"$app" link OB-9 blocks OB-7 >/dev/null
"$app" link OB-7 evidence https://example.com/crash >/dev/null
"$app" attach OB-7 ../assets/icons/tavlane-dark.png >/dev/null
"$app" claim OB-7 --agent claude >/dev/null
"$app" edit OB-14 --how-to-test "- [ ] Open the file" --status "In Progress" >/dev/null
"$app" edit OB-14 --status Review >/dev/null
# Two design pages: a flow, an ER diagram, a prototype, a note, and two comments on the first.
"$app" canvas-add OB "Export" --mermaid 'flowchart LR
  start([Export]) --> kind{Which file?}
  kind -->|JSON| all[Write every project]
  kind -->|CSV| one[Write one project]
  all --> done([Saved])
  one --> done' >/dev/null
"$app" canvas-edit OB-C1 --mermaid 'erDiagram
  PROJECT ||--o{ TASK : has
  TASK ||--o{ LABEL : wears
  PROJECT {
    uuid id PK
    string name
    string key
  }
  TASK {
    uuid id PK
    uuid project_id FK
    string title
    date due
  }
  LABEL {
    uuid id PK
    string name
  }' >/dev/null
mkdir -p "$work/page"
printf '<!doctype html><title>Export</title><style>body{font:16px sans-serif;margin:32px}button{padding:8px 16px}</style><h1>Export</h1><p>Choose a file.</p><button onclick="this.textContent=1">Save</button>' >"$work/page/index.html"
"$app" prototype-add OB "Export, one step" --folder "$work/page" --canvas OB-C1 >/dev/null
"$app" canvas-edit OB-C1 --add-nodes '[{"id":"note","type":"text","text":"Ask Sam if CSV is enough","color":"yellow"},{"id":"task","type":"task","task":"OB-7"}]' >/dev/null
"$app" canvas-comment OB-C1 "Should the file name have the date in it?" --on note >/dev/null
"$app" canvas-comment OB-C1 "The arrows cross here" --x 60 --y 60 >/dev/null
"$app" canvas-add OB "Later" >/dev/null
# A prototype with three versions, two options, and three knobs. Its page runs only where WebKitGTK is.
mkdir -p "$work/about/css"
cat >"$work/about/index.html" <<'PAGE'
<!doctype html>
<title>About</title>
<link rel="stylesheet" href="css/site.css">
<main class="about">
  <p class="name">Ada Quill</p>
  <h1>I build small tools and write about them.</h1>
  <p>Ten years of making software that starts fast and stays out of the way – every day.</p>
  <a class="button" href="#contact">Say hello</a>
</main>
PAGE
printf ':root { --size: 44px; --accent: #2b5bd7; }\nbody { font: 18px/1.5 sans-serif; margin: 0; background: #fbf7f0; color: #222; }\n.about { max-width: 760px; margin: 0 auto; padding: 72px 32px; }\nh1 { font-size: var(--size); line-height: 1.15; }\n.button { display: inline-block; padding: 10px 20px; border-radius: 8px; background: var(--accent); color: #fff; }\n' >"$work/about/css/site.css"
printf '[{"name":"Heading size","kind":"number","var":"--size","min":28,"max":72,"step":2,"unit":"px","value":44},{"name":"Accent","kind":"color","var":"--accent","options":["#2b5bd7","#b4490f","#2b7a4b"],"value":"#2b5bd7"},{"name":"Shadow","kind":"switch","var":"--shadow","value":true},{"name":"Look","kind":"choice","var":"--look","options":["calm","loud"],"value":"calm"}]' >"$work/about/tweaks.json"
"$app" prototype-add OB "About page" --folder "$work/about" >/dev/null
echo "p { max-width: 560px; }" >>"$work/about/css/site.css"
"$app" prototype-save OB-P2 --folder "$work/about" --note "Larger heading" >/dev/null
echo ".name { font-family: serif; font-weight: 700; }" >>"$work/about/css/site.css"
"$app" prototype-save OB-P2 --folder "$work/about" --note "Option A" >/dev/null
echo ".about { text-align: center; }" >>"$work/about/css/site.css"
"$app" prototype-save OB-P2 --folder "$work/about" --variant B >/dev/null
"$app" prototype-edit OB-P2 --state review --task OB-7 >/dev/null
# The brief of the project, and its repository where git is there.
"$app" project-edit OB --notes "The app itself: a **native** project manager with a Rust core. Fast, local, and quiet.

## Rules to follow

- Every rule gets a test in the core first.
- No server, no sign-in, no telemetry.
- Run \`cargo test\` before you move a task to Review." >/dev/null
# Something in the archive: tasks, a design page, a prototype, and a project of its own.
for id in OB-1 OB-2 WEB-1; do "$app" archive $id >/dev/null; done
"$app" canvas-archive "$("$app" canvas-add OB "Old map" | grep -o 'OB-C[0-9]*' | head -1)" >/dev/null
"$app" project-add "Trip planner" --key TRIP >/dev/null && "$app" add TRIP "Book the train" >/dev/null
unset TAVLANE_ACTOR
if command -v git >/dev/null; then
  mkdir -p "$work/tavlane" && git -C "$work/tavlane" init -q && "$app" repository OB "$work/tavlane" >/dev/null
fi

# page:layout. A page is what TAVLANE_PAGE opens (main.rs); a layout is one of the settings file.
pages="home: overview: overview-edit: overview-folder: items:kanban items:list items:table items:gantt modules: modules-new: modules-list: insights: insights-more: overview-access: project-details: project-columns: project-columns-delete: project-labels: project-labels-edit: project-repository: project-agents: project-danger: project-danger-ask: new-project: first-start: archive: archive-open: archive-empty: no-tasks:kanban no-tasks:list confirm:kanban conflict: error:kanban update: broken: task:kanban page:kanban review:kanban search:kanban search-find:kanban search-nothing:kanban settings: settings-general: settings-tasks: settings-agents: settings-data: settings-about: new-task:kanban new-task-read:kanban new-task-date:kanban new-task-another:kanban new-task-empty:kanban handoff:kanban theme:kanban projects:kanban menu:kanban swimlanes:kanban folded:kanban filtered:kanban nothing:kanban filter:kanban display:kanban toast:kanban chosen:list folded:list date:list cell:table columns:table sorted:table items:calendar week:calendar drag:calendar add:calendar design: design-chosen: design-add: design-pages: design-comments: design-prototype: design-empty: design-tool: design-drag: design-to-page: diagram: diagram-text: prototype: prototype-phone: prototype-code: prototype-adjust: prototype-comment: prototype-versions: prototype-old-version: prototype-approved: months:gantt drag:gantt undated:gantt"
[ -z "${ONLY:-}" ] || pages="$ONLY"

shoot() { # appearance page layout
  name="$2${3:+-$3}-$1"
  mkdir -p "$work/$name/Tavlane"
  printf 'appearance=%s\nlayout=%s\nupdates=false\n' "$([ "$1" = light ] && echo 1 || echo 2)" "${3:-kanban}" >"$work/$name/Tavlane/settings"
  # The first start has a store without a project.
  store="$TAVLANE_STORE"
  [ "$2" = first-start ] && store="$work/$name/store.sqlite"
  case "$2" in archive-empty|no-tasks)
    store="$work/$name/store.sqlite"
    cp "$work/none/"* "$work/$name/"
    "$app" --store "$store" project-add "Field notes" >/dev/null ;;
  esac
  if [ "$2" = broken ]; then
    store="$work/$name/store.sqlite"
    echo "this is no store, only text that is long enough to be read as one" >"$store"
    mkdir -p "$work/$name/Backups" && echo '{}' >"$work/$name/Backups/Tavlane 2026-12-29.json"
  fi
  TAVLANE_STORE="$store" XDG_CONFIG_HOME="$work/$name" TAVLANE_PAGE="$2" OUT="$out/$name.png" APP="$app" \
    xvfb-run -a -s "-screen 0 1440x900x24" dbus-run-session -- sh -c \
    '"$APP" & p=$!; sleep "${WAIT:-3}"; import -window root "$OUT"; kill $p' >"$work/$name.log" 2>&1 || true
  [ -s "$out/$name.png" ] || { echo "no picture of $name:"; tail -5 "$work/$name.log"; return 1; }
}

failed=0
for look in light dark; do
  # Four at a time: each has a screen and a store of its own to read.
  n=0
  for one in $pages; do
    shoot "$look" "${one%%:*}" "${one#*:}" & eval "p$n=$!"
    n=$((n + 1))
    if [ $n = 4 ]; then
      for i in 0 1 2 3; do eval "wait \$p$i" || failed=1; done
      n=0
    fi
  done
  while [ $n -gt 0 ]; do n=$((n - 1)); eval "wait \$p$n" || failed=1; done
done
ls "$out" | wc -l | xargs echo "pictures in $out:"
exit $failed
