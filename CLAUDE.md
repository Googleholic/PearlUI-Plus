# PearlUI+
Googleholic's own version of PearUI (a Mac-style menu bar, Dock, search and Control Center for Windows), based on PearUI by Guru Swarupa (MIT).

## Where things live
- Code: F:\Dev\Development\Computer Applications\PearUI     GitHub: Googleholic/PearlUI-Plus (public, `origin`)
- Original project: guruswarupa/PearUI (`upstream`, fetch only). Old fork Googleholic/PearUI (`old-fork`), left as it is.
- Builds: dist\publish (install), dist\release (installer). dist\backup = official 1.6.9, keep it.
- Installed app: %LOCALAPPDATA%\PearUI\app. Settings: %APPDATA%\PearUI (not touched by installs).
- Secrets: none.

## How to run, build, deploy
- Build and install over the running app: `fork\install.ps1` (on the owner's PC, run it from the Claude app's Terminal panel: the app sees a stale copy of AppData).
- New PearUI releases: the weekly (Monday morning) `PearUI sync` workflow opens a pull request (or an issue when it clashes). Merge it only on the owner's yes, then `git pull` and run `fork\install.ps1`. By hand: `fork\update.ps1`.
- Tests: `dotnet test tests\PearUI.Tests`.
- Installer for others: `fork\release.ps1 -Version x.y.z.n` (releases go to Googleholic/PearlUI-Plus).
- Publish: push a tag fork-vx.y.z.n (Fork release workflow builds, tests and publishes the installer); never push v* tags.

## Rules and decisions
- 22 Dec 2026: keep our own version as PearlUI+ in its own repo; no pull requests to the original.
- Only visible names say PearlUI+. The exe, AppData folders, window titles and installer AppId stay PearUI, so settings, Dock and hooks keep working.
- Keep the MIT licence and Guru Swarupa's copyright notice; say "based on PearUI".
- Keep our changes in new files where possible, to keep upstream merges easy.
- 22 Dec 2026: OLED care is off by default in the public app (opt-in in Settings).
- 22 Dec 2026: background checks are hourly or event driven (Server widget hourly plus on click); nothing polls every few seconds where Windows has an event.
- 22 Dec 2026: nothing specific to the owner's PC (folders, drive names, project names) goes in defaults, tests or docs: the repo is public.
- New features go in their own files with a switch in Settings and use the Liquid Glass parts; audit notes are in .orchestrator\notes (not in git).
