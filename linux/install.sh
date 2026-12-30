#!/bin/sh
# Installs Tavlane for this user: the `tavlane` executable (the app, and the agent command when
# given arguments), a desktop entry, and the icon. Nothing needs root.
#
# From a release download: run ./install.sh in the unpacked folder; it installs the binary beside it.
# From the source: it builds first. Needs Rust (rustup) and the GTK 4 headers:
#   sudo apt install build-essential libgtk-4-dev
# The font and the other app icons are inside the binary.
set -eu
cd "$(dirname "$0")"

if [ -x ./tavlane ] && [ -f ./tavlane.png ]; then
  binary=./tavlane icon=./tavlane.png
else
  if ! command -v cargo >/dev/null 2>&1; then
    echo "Rust's cargo is required to build Tavlane. Install the stable toolchain from https://rustup.rs and try again." >&2
    exit 1
  fi
  if ! command -v pkg-config >/dev/null 2>&1 || ! pkg-config --atleast-version=4.12 gtk4; then
    echo "GTK 4.12 development files are required to build Tavlane." >&2
    echo "Install libgtk-4-dev (Ubuntu/Debian), gtk4 (Arch), or gtk4-devel (Fedora)." >&2
    exit 1
  fi
  cargo build --release --locked
  binary=target/release/tavlane icon=../assets/icons/tavlane-dark.png
fi

bin="${XDG_BIN_HOME:-$HOME/.local/bin}"
data="${XDG_DATA_HOME:-$HOME/.local/share}"
id=io.github.satyasootar.Tavlane

install -Dm755 "$binary" "$bin/tavlane"
# An icon already chosen in Settings stays.
[ -f "$data/icons/hicolor/256x256/apps/$id.png" ] || install -Dm644 "$icon" "$data/icons/hicolor/256x256/apps/$id.png"
mkdir -p "$data/applications"
# The full path: launchers don't always have ~/.local/bin on their PATH.
cat > "$data/applications/$id.desktop" <<DESKTOP
[Desktop Entry]
Type=Application
Name=Tavlane
Comment=Plan. Organize. Execute.
Exec=$bin/tavlane
Icon=$id
Categories=Office;ProjectManagement;
StartupWMClass=$id
DESKTOP

if [ -e /usr/bin/tavlane ]; then
  echo "Tavlane is also installed as a package (/usr/bin/tavlane). This copy comes first; both use the same data." >&2
fi
echo "installed $bin/tavlane"
