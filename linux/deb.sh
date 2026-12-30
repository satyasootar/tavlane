#!/bin/sh
# Makes the .deb from the release build: linux/deb.sh 1.3.0 OUT.deb
# Runs on Ubuntu or Debian after `cargo build --release`, with dpkg-dev there. Older systems than the one it
# runs on can't install the result, since it asks for the libraries it was built with.
set -eu
[ $# -eq 2 ] || { echo "Use: linux/deb.sh VERSION OUT.deb" >&2; exit 1; }
# A test version (0.4.90-test) comes before 0.4.90: apt sorts ~ before everything.
version=$(printf %s "$1" | sed 's/-/~/')
mkdir -p "$(dirname "$2")"
out="$(cd "$(dirname "$2")" && pwd)/$(basename "$2")"
cd "$(dirname "$0")"

id=io.github.satyasootar.Tavlane
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
root="$work/root"
install -Dm755 target/release/tavlane "$root/usr/bin/tavlane"
install -Dm644 ../assets/icons/tavlane-dark.png "$root/usr/share/icons/hicolor/256x256/apps/$id.png"
install -Dm644 ../LICENSE "$root/usr/share/doc/tavlane/copyright"
install -Dm644 fonts/Inter-LICENSE.txt "$root/usr/share/doc/tavlane/Inter-LICENSE.txt"
mkdir -p "$root/usr/share/applications" "$root/DEBIAN"
cat > "$root/usr/share/applications/$id.desktop" <<DESKTOP
[Desktop Entry]
Type=Application
Name=Tavlane
Comment=Plan. Organize. Execute.
Exec=tavlane
Icon=$id
Categories=Office;ProjectManagement;
StartupWMClass=$id
DESKTOP

# Once the repository has its key (linux/apt/README.md), the package brings its address along, so
# `apt upgrade` updates a copy that was installed from the file.
if [ -f apt/tavlane.asc ]; then
  install -Dm644 apt/tavlane.asc "$root/usr/share/keyrings/tavlane.asc"
  install -Dm644 apt/tavlane.sources "$root/etc/apt/sources.list.d/tavlane.sources"
  echo /etc/apt/sources.list.d/tavlane.sources > "$root/DEBIAN/conffiles"
fi

# The libraries the program is linked to, with the versions it needs.
mkdir "$work/debian"
printf 'Source: tavlane\n\nPackage: tavlane\nArchitecture: amd64\n' > "$work/debian/control"
depends=$(cd "$work" && dpkg-shlibdeps -O root/usr/bin/tavlane | sed -n 's/^shlibs:Depends=//p')
[ -n "$depends" ] || { echo "No libraries found for tavlane." >&2; exit 1; }

cat > "$root/DEBIAN/control" <<CONTROL
Package: tavlane
Version: $version
Architecture: amd64
Maintainer: satyasootar <satyasootar@users.noreply.github.com>
Installed-Size: $(du -sk "$root/usr" | cut -f1)
Depends: $depends
Recommends: libwebkitgtk-6.0-4
Section: utils
Priority: optional
Homepage: https://github.com/satyasootar/tavlane
Description: Local project manager for you and your AI agents
 Boards, lists, a calendar, a timeline, diagrams, and prototypes in one local
 file, without an account or a server. The tavlane command and its MCP server
 let AI agents read and change the same tasks.
 .
 WebKitGTK is only needed to open prototypes inside the app.
CONTROL
dpkg-deb --root-owner-group -Zxz --build "$root" "$out"
