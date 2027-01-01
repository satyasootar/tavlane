# Privacy

Last changed: 1 January 2027

The Tavlane app collects nothing about you. It has no account, no analytics, no advertising, and no crash
reporting. Your projects stay in files on your own computer. The website counts its visits, without cookies. This text covers the Tavlane apps, the
`tavlane` command, and the website.

## What Tavlane keeps, and where

Your projects, tasks, designs, prototypes, images, settings, and daily backups are in one folder on your
computer:

| App | Folder |
| --- | --- |
| Windows, from GitHub | `%APPDATA%\Tavlane` |
| Windows, from the Microsoft Store | `%USERPROFILE%\Tavlane` (or `Tavlane Data`) |
| Linux | `~/.local/share/Tavlane` |
| macOS | `~/Library/Application Support/Tavlane` |

With both Windows versions installed, both use the Microsoft Store version's folder. On Windows, what
prototype pages store while they run and small pictures of them are kept apart, in `%LOCALAPPDATA%\Tavlane`.
A secret you give to a connector is kept in your system's own password store.

The files are not encrypted by Tavlane. Whoever can open files under your user account can read them.

## When Tavlane goes online

- **Updates.** The versions from GitHub ask GitHub whether there is a newer release: shortly after the
  start, and on Windows every hour while the app is open. GitHub sees your IP address, as with any visit, and the name of the app.
  Nothing about your projects is sent. You can turn this off in Settings. The Microsoft Store version
  doesn't ask: the Store updates it. A copy installed with apt doesn't ask either.
- **Connectors.** A connector runs only after you add it and turn it on. It contacts the services you
  set it up for, with the permissions you saw when you added it. The macOS app and the command run connectors.
- **Links.** A link you click opens in your browser.

Prototype pages can't reach the internet from inside the app. On Windows they are drawn with Microsoft
Edge WebView2, a part of Windows with [Microsoft's own privacy statement](https://privacy.microsoft.com/privacystatement).

## AI tools

Tavlane contains no AI and sends nothing to one. If you connect a tool such as Claude Code, Codex, or
Cursor, that tool can read and change your projects through the `tavlane` command, and what it reads goes to
that tool's provider under its own terms. Hand off puts text on your clipboard; where you paste it is up to you.

## Deleting your data

Delete a project or a task in the app, or delete the folder above to remove everything. Uninstalling
Tavlane leaves the folder where it is, so your projects are still there if you install it again.

## The website

The website sets no cookies and uses no browser storage. Its home and docs pages count visits with
[Vercel Web Analytics](https://vercel.com/docs/analytics/privacy-policy): the page, the time, the page you came from, your
country, region, and city, and the kind of device, system, and browser. This is used for totals only and isn't tied to your name or IP
address. To count a visitor once, Vercel makes a code from the request and discards it after 24 hours.

The site's fonts and scripts come from the site itself. The company that hosts it (Vercel) and GitHub, where the downloads are, see your IP
address when you visit, as every web server does.

## Children

The app collects no personal information from anyone, children included, and the website counts visits only as described above.

## Changes and questions

A change to this text is a change in the [public repository](https://github.com/satyasootar/tavlane/commits/main/PRIVACY.md),
with its date. Ask a question by [opening an issue](https://github.com/satyasootar/tavlane/issues); issues are public.
