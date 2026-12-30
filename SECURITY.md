# Security

## Reporting a problem

Please don't open a public issue. Use GitHub's private form:
[Report a vulnerability](https://github.com/satyasootar/tavlane/security/advisories/new).

Say what can happen, how to make it happen, and which version and system you used. Leave real project data
out. You get an answer as soon as possible, and credit in the release notes if you want it.

## Which versions get fixes

The newest release. The app offers it by itself, and the Microsoft Store installs it.

## What counts

Tavlane runs on your computer without a server, so these matter most:

- A prototype page that reaches the network, your files, or another prototype.
- An update that installs something other than a file of this repository's releases.
- A connector that does more than the permissions it asked for, or a secret that ends up in a file, an export, or a log.
- An export or import file that runs code or writes outside Tavlane's folder.
- A path that lets a prototype or an attachment leave its folder.

An AI tool you connected can read and change your projects: that is what connecting it means. Another
program running under your user account can read Tavlane's files; they are not encrypted.
