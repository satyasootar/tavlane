# The apt repository

`sudo apt install tavlane` on Ubuntu 24.04, Debian 13, and later (Intel and AMD). `apt.yml` makes it anew from the
published releases after each release, and puts it on GitHub Pages. Until the steps below are done it does nothing.

## Set up once

On a Linux computer or in WSL:

1. Make the key. Choose a passphrase as it asks for one, and keep it.

   ```sh
   gpg --quick-generate-key "Tavlane packages" rsa4096 sign never
   ```

2. Write both halves to files:

   ```sh
   gpg --armor --export "Tavlane packages" > linux/apt/tavlane.asc
   gpg --armor --export-secret-keys "Tavlane packages" > ~/tavlane-private.asc
   ```

   Commit `linux/apt/tavlane.asc`: it is the public half. **Never commit `tavlane-private.asc`.**
3. On GitHub › Settings › Secrets and variables › Actions, add two secrets: `APT_SIGNING_KEY`, the whole text of
   `tavlane-private.asc`, and `APT_SIGNING_PASSPHRASE`.
4. Keep a copy of `tavlane-private.asc` and the passphrase somewhere safe that is not this computer, then delete the
   file. If the key is lost, everyone who installed Tavlane this way has to do it again.
5. On GitHub › Settings › Pages, choose GitHub Actions as the source.
6. In the same place as the secrets, under Variables, add `APT_REPOSITORY` with the value `true`.

The first release after that has a `.deb` that brings the repository's address along. To publish without a release,
run the workflow Apt repository by hand.

The address in `tavlane.sources` is on every computer that installed Tavlane: change it only before the first release,
in `publish.sh` too.

## Install

```sh
sudo curl -fsSLo /usr/share/keyrings/tavlane.asc https://satyasootar.github.io/tavlane/tavlane.asc
sudo curl -fsSLo /etc/apt/sources.list.d/tavlane.sources https://satyasootar.github.io/tavlane/tavlane.sources
sudo apt update && sudo apt install tavlane
```

Or download `tavlane.deb` from the newest release and run `sudo apt install ./tavlane.deb`, which does the same.
`sudo apt upgrade` updates it with everything else; this copy never updates itself.

`sudo apt purge tavlane` removes the app, the address, and the key. Your data stays in `~/.local/share/Tavlane`.

Did you use `install.sh` before? That copy in `~/.local/bin` comes first and stays the one that opens. Both use the
same data, so remove the old one:

```sh
rm ~/.local/bin/tavlane ~/.local/share/applications/io.github.satyasootar.Tavlane.desktop
```
