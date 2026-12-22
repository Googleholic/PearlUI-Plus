# Security Policy

## Supported versions

Security fixes go into the latest release. Please update before reporting.

## Reporting a vulnerability

Please **don't** open a public issue for a security problem.

Report it privately with GitHub's [private vulnerability reporting](https://github.com/Googleholic/PearlUI-Plus/security/advisories/new) (Security tab → *Report a vulnerability*). Include:

- what the problem is and what an attacker could do with it,
- steps to reproduce it, and your Windows and PearlUI+ versions,
- any proof of concept or logs that help.

You'll get a reply within a few days. We'll work on a fix, credit you if you'd like, and publish an advisory once a fixed release is available.

## What PearlUI+ touches

PearlUI+ runs as a normal user without administrator rights. These parts reach further than its own windows:

- **Window buttons (on by default):** loads `PearHook64.dll` into other apps to draw the Mac buttons. Games and the apps you exclude are left alone.
- **Shortcuts (on by default):** watches key presses to recognise shortcuts. Nothing you type is recorded.
- **Notifications (on by default):** turns off Windows' own pop-up banners while PearlUI+ shows them, and gives them back when it quits.
- **Performance page:** stops optional services and applies privacy tweaks, only the ones you tick.
- **Installer options:** Terminal styling, Linux commands (Git for Windows tools on your PATH) and start-up at sign-in.

PearlUI+ collects no data about you. Every network request it makes is listed in the [Privacy Policy](PRIVACY.md#network-requests). You can turn the automatic update check off in Settings → About.
