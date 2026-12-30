#!/bin/bash
# Makes the apt repository in the folder OUT from the .deb files of the published releases:
#   linux/apt/publish.sh OUT
# It is made whole each time, so nothing is kept between runs, and a draft or a test version is never in it.
# Needs gh (with GH_TOKEN and GH_REPO), apt-ftparchive (apt-utils), and gpg; APT_SIGNING_KEY is the private
# key, APT_SIGNING_PASSPHRASE its passphrase or empty.
set -euo pipefail
here=$(cd "$(dirname "$0")" && pwd)
mkdir -p "$1"
out=$(cd "$1" && pwd)
fail() { echo "::error::$1"; exit 1; }
[[ -f "$here/tavlane.asc" ]] || fail "linux/apt/tavlane.asc, the public key, is missing (linux/apt/README.md)."
[[ -n "${APT_SIGNING_KEY:-}" ]] || fail "The APT_SIGNING_KEY secret is missing."

# The newest five versions.
kept=0
mkdir -p "$out/pool"
tags=$(gh release list --exclude-drafts --exclude-pre-releases --limit 30 --json tagName --jq '.[].tagName')
for tag in $tags; do
  name="tavlane_${tag#v}_amd64.deb"
  # Releases from before the .deb have none.
  gh release view "$tag" --json assets --jq '.assets[].name' > "$out/names"
  grep -qxF "$name" "$out/names" || continue
  gh release download "$tag" --pattern "$name" --dir "$out/pool"
  kept=$((kept + 1))
  [[ $kept -lt 5 ]] || break
done
rm -f "$out/names"
[[ $kept -gt 0 ]] || fail "No published release has a .deb yet."

cd "$out"
packages=dists/stable/main/binary-amd64
mkdir -p "$packages"
apt-ftparchive packages pool > "$packages/Packages"
gzip -9 --keep "$packages/Packages"
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
release=APT::FTPArchive::Release
# Written elsewhere first, or it would list itself.
apt-ftparchive -o $release::Origin=Tavlane -o $release::Label=Tavlane -o $release::Suite=stable \
  -o $release::Codename=stable -o $release::Architectures=amd64 -o $release::Components=main \
  release dists/stable > "$work/Release"
mv "$work/Release" dists/stable/Release

export GNUPGHOME="$work/keys"
mkdir -m 700 "$GNUPGHOME"
gpg --batch --quiet --import <<< "$APT_SIGNING_KEY"
sign() { gpg --batch --yes --pinentry-mode loopback --passphrase-fd 0 "$@" dists/stable/Release <<< "${APT_SIGNING_PASSPHRASE:-}"; }
sign --clearsign --output dists/stable/InRelease
sign --armor --detach-sign --output dists/stable/Release.gpg
# What people have is the public key of this repository: a signature of another key would lock them all out.
gpg --batch --dearmor < "$here/tavlane.asc" > "$work/public.gpg"
gpgv --keyring "$work/public.gpg" dists/stable/InRelease > /dev/null || fail "APT_SIGNING_KEY doesn't belong to linux/apt/tavlane.asc."

cp "$here/tavlane.asc" "$here/tavlane.sources" .
cat > index.html <<'HTML'
<!doctype html>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width">
<title>Tavlane for Ubuntu and Debian</title>
<style>body { font: 16px/1.5 system-ui; max-width: 46rem; margin: 4rem auto; padding: 0 1rem; color-scheme: light dark } pre { overflow: auto }</style>
<h1>Tavlane for Ubuntu and Debian</h1>
<pre>sudo curl -fsSLo /usr/share/keyrings/tavlane.asc https://satyasootar.github.io/tavlane/tavlane.asc
sudo curl -fsSLo /etc/apt/sources.list.d/tavlane.sources https://satyasootar.github.io/tavlane/tavlane.sources
sudo apt update
sudo apt install tavlane</pre>
<p><a href="https://github.com/satyasootar/tavlane">About Tavlane</a></p>
HTML
