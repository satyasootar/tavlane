# Contributing to Tavlane

Thank you for helping. Tavlane is a project manager for one person and their AI agents: three native apps
(Windows, Linux, macOS) on one Rust core.

## Before you start

- **Open an issue first**, for a bug or an idea, and wait for an answer before a large change. A small fix
  (a typo, an obvious bug) can come as a pull request right away.
- Tavlane stays small on purpose: no accounts, no server, no analytics. Ideas that need one of these don't fit.
- A security problem doesn't go in an issue: see [SECURITY.md](SECURITY.md).

## Build and test

[Build from source](README.md#build-from-source) has the steps for each platform. Then:

| Part | Folder | Check |
| --- | --- | --- |
| Core (rules, storage, the `tavlane` command) | `core/` | `cargo fmt --check`, `cargo clippy --all-targets -- -D warnings`, `cargo test` |
| Windows | `windows/` | `dotnet test tests/Tavlane.Core.Tests -c Release` |
| Linux | `linux/` | `cargo fmt --check`, `cargo clippy --all-targets`, `cargo test` |
| macOS | `mac/` | `build.sh`, which must show no warnings |
| Website | `site/` | `npm run build` |

Never try a change on your real projects. Set `TAVLANE_STORE` (the command and Linux) or `APP_STORE` (the
Windows and Mac apps) to a file in your temp folder.

## How the code is laid out

The second half of [AGENTS.md](AGENTS.md) is the map: what each file does and the rules it follows. The short form:

- Every rule and check lives in `core/`, with a test. The apps draw what it answers.
- Colors, movement, and controls come from the app's shared files (`Theme.cs` and `Motion.cs` on Windows), not from a page.
- When a feature comes to an app or changes there, update its row in [FEATURE_PARITY.md](FEATURE_PARITY.md).

## A good pull request

- One thing, with a title that says what changes for the person using it.
- What you tested, on which system. For anything you can see: a picture, light and dark.
- No new dependency without a reason in the description.
- Written with an AI tool? That's welcome. You are the author: read it, run it, and be ready to explain it.

By sending a pull request you agree that your work is under the [MIT License](LICENSE).

Please be kind: the [code of conduct](CODE_OF_CONDUCT.md) applies everywhere in the project.
