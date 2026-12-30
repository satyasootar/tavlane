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
"$app" edit OB-14 --how-to-test "- [ ] Open the file" >/dev/null
unset TAVLANE_ACTOR

# page:layout. A page is what TAVLANE_PAGE opens (main.rs); a layout is one of the settings file.
pages="home: overview: items:kanban items:list items:table items:gantt modules: labels: archived: task:kanban page:kanban review:kanban search:kanban settings:kanban new-task:kanban new-task-read:kanban new-task-date:kanban new-task-another:kanban new-task-empty:kanban handoff:kanban theme:kanban projects:kanban menu:kanban swimlanes:kanban folded:kanban filtered:kanban nothing:kanban filter:kanban display:kanban toast:kanban chosen:list folded:list date:list cell:table columns:table sorted:table items:calendar week:calendar drag:calendar add:calendar months:gantt drag:gantt undated:gantt"
[ -z "${ONLY:-}" ] || pages="$ONLY"

shoot() { # appearance page layout
  name="$2${3:+-$3}-$1"
  mkdir -p "$work/$name/Tavlane"
  printf 'appearance=%s\nlayout=%s\nupdates=false\n' "$([ "$1" = light ] && echo 1 || echo 2)" "${3:-kanban}" >"$work/$name/Tavlane/settings"
  XDG_CONFIG_HOME="$work/$name" TAVLANE_PAGE="$2" OUT="$out/$name.png" APP="$app" \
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
