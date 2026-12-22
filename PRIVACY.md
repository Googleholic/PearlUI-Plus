# PearlUI+ Privacy Policy

**Last updated: 22 December 2026**

PearlUI+ is a free, open-source desktop shell for Windows (a menu bar, Dock, search, All Apps, Control Center, Stage Manager, a terminal and keyboard shortcuts). It is Googleholic's version of PearUI, which is made by Guru Swarupa (<https://github.com/guruswarupa/PearUI>). The source code of PearlUI+ is public at <https://github.com/Googleholic/PearlUI-Plus>.

**The short version:** PearlUI+ has no account, no advertising, and no analytics or telemetry. It does not collect your personal information and does not sell or share it. Everything it remembers stays on your PC. The only network requests it makes are the ones listed under [Network requests](#network-requests), and each is needed for a feature you can see.

## What PearlUI+ does on your PC

To do its job, PearlUI+ uses some information that stays on your device. None of it is sent anywhere.

| What | Why | Where it stays |
|---|---|---|
| **Your settings** (theme, pinned Dock apps, shortcuts, folders in All Apps, and so on) | To remember how you set PearlUI+ up | `%APPDATA%\PearUI\settings.json` |
| **Open windows and running programs** (their titles, names, icons and thumbnails) | To show the Dock, Stage Manager previews, Alt+number window switching and the background-apps list | Memory only (not saved) |
| **Clipboard history**: text you copy, and images only if you turn that on | The clipboard history feature (Win+Shift+V). Anything an app (a password manager, for example) marks as excluded from clipboard history is never recorded, whichever of Windows' two ways it uses to mark it ("ExcludeClipboardContentFromMonitorProcessing", or "CanIncludeInClipboardHistory" set to 0). Images are optional and off by default ("Keep copied images" in Settings → Menu Bar): when on, only images copied without any text are kept, up to 8 megapixels each and the 30 most recent unpinned ones. You can turn the feature off, delete single items, or clear all of it (pinned items stay until you unpin or delete them) | `%APPDATA%\PearUI\clipboard.dat`, encrypted for your Windows user (DPAPI). Each kept image is a PNG in `%APPDATA%\PearUI\clips\<id>.bin`, encrypted the same way, and deleted when you delete it or clear the history |
| **The Shelf** (only if you turn it on) | To remember the files you put on the Shelf between restarts. Only their paths are saved, never the files' contents | `%APPDATA%\PearUI\shelf.json` (plain text) |
| **Terminal command history**: commands you type in PearlUI+ Terminal (on by default) | To search your history between sessions. Lines that look like they carry a password, token or key are left out, and so are lines that start with a space. No check catches every secret, so start a line with a space if you are unsure | `%APPDATA%\PearUI\terminal-history.json` and its backup (plain text, up to 2,000 commands), which only your Windows account and Windows itself may read. Turn it off or clear it in Settings → General, or clear it from the terminal's history panel |
| **File names on your drives** (only while files are searched) | To find files. Your user folder, and drives Windows Search covers in full, are looked up in Windows' own search index. For your other built-in drives and cloud folders, PearlUI+ goes through the folders and notes the name and date of each file and folder, never what is in a file. You choose the drives, and folders to leave out, in Settings → Search | Memory only: the list is made again after each start |
| **VPN** (only when Private Internet Access is on this PC and the menu bar item or tile is used) | To show whether it is connected, the region and your IP address, and to connect, disconnect or pause it. PearlUI+ asks Private Internet Access's own program (`piactl`) on this PC, and never sees your sign-in | Memory only. During a pause, the time it ends is in `%APPDATA%\PearUI\vpn-pause.json`, and a small hidden Windows command waits to reconnect even if PearlUI+ is closed. Both go when the pause is over |
| **Whether an app uses the microphone or camera, for Focus during calls** (off by default) | To turn Do Not Disturb on during calls. PearlUI+ sees which app uses them, never sound or picture | The setting, your list of call apps and whether PearlUI+ turned Do Not Disturb on are in `settings.json` |
| **How long the PC has been left alone** (OLED care, off until you switch it on in Settings) | To put the menu bar, Dock and widgets out of sight and bring them back. It asks Windows when a key or the mouse was last used, and whether a video is playing. It does not look at which key | Not saved |
| **Keyboard shortcuts** | PearlUI+ watches key presses to recognise shortcuts such as Win+1 or Alt+Space. It only checks whether a key combination is one of your shortcuts. It does **not** record, store or send what you type | Not saved |
| **Wi-Fi and Bluetooth status, battery, volume, brightness, now-playing media** | To show them in the menu bar and Control Center, and to let you change them | Read from Windows when needed, not saved |
| **Your macOSicons API key and picked icons** (only if you use that option) | To search the icon library and show the icons you chose | The key is in `%APPDATA%\PearUI\settings.json` (plain text, so keep that file private); picked icons are in `%APPDATA%\PearUI\macicons\`; WhiteSur icons are in `%APPDATA%\PearUI\whitesur\` |
| **Notifications** (only with "Show notifications in PearlUI+" on, the default) | To show Windows notifications in PearlUI+ banners and in the menu bar list, PearlUI+ reads the notification list Windows keeps for your account (title, text and the app they came from). It also turns off Windows' pop-up banners for your apps, and gives them back when PearlUI+ quits | Read from Windows when needed and kept in memory only. The old banner settings are remembered in `%APPDATA%\PearUI\notification-banners.json` |
| **Calendar links** (only if you add one) | To show your agenda | `%APPDATA%\PearUI\calendars.dat`, encrypted for your Windows account |
| **Claude usage** (only when Claude Code is on this PC and the menu bar item is on) | To show how much of your Claude limits is used, and to work out the month. PearlUI+ reads the usage counts in the transcripts Claude Code keeps on this PC, not what was said | `%APPDATA%\PearUI\claude-usage.json` (plain text): usage percentages and totals, the names of the transcripts and how far each was read, and a scrambled account number (a hash). No sign-in token, name or email address. The name and email address of your Claude account are shown in the card, read from Claude Code's own settings |
| **Claude sessions** (part of the same menu bar item) | To list the Claude sessions running on this PC and show when one needs you. PearlUI+ reads the small status files Claude Code keeps about them (`%USERPROFILE%\.claude\sessions\<number>.json`: name, folder, and whether it is working, idle or waiting) | Memory only (not saved). Nothing is written there, and nothing from them is sent anywhere |
| **Finder tags, renames and window tiling** | To keep your tags, finish or undo a batch rename that was cut short, and put tiled windows back | `%APPDATA%\PearUI\finder-tags.json`, `renaming\`, `unfinished-files.txt` and `tiling.json` (plain text, with file paths) |
| **Icon and wallpaper caches** | So icons and wallpapers load quickly | `%LOCALAPPDATA%\PearUI\` |
| **Error log** | To help fix crashes. It stays on your PC and is never sent automatically | `%APPDATA%\PearUI\error.log` |

Desktop widgets (clock, calendar, battery and system stats) read what they show from Windows on your PC. They add no network requests (the Weather, Speed Test, Claude Duet and Server widgets are the exceptions, listed below): the calendar widget shows events from the calendar links you already added, fetched as described under [Network requests](#network-requests).

PearlUI+ never records from your camera or microphone and does not read your contacts or location. It only checks whether a camera or microphone is in use (and by which app) to show the menu bar indicators and, if you turn it on, for Focus during calls, and it can switch them off for you when you ask. The calendar feature reads only the calendar links you add yourself.

Features added later keep what they need on your PC. Window layouts save window titles as plain text in `settings.json`. Rules, notification rules, snippets, your own server commands and the address of a web value are stored as plain text in `settings.json` too, so do not put a secret in them. Settings backups stay on the PC for two weeks and hold your settings as they are, keys included; an export names apps and folders and holds passwords and keys only if you tick the box. Bookmarks in search are read from your browsers' bookmark files, read-only, and kept in memory. Tidy Downloads keeps undo records with file paths in the data folder. Sharing part of the screen neither saves nor sends the picture.

Three features, all off until you set them up, send something: **Telegram alerts** send notifications from the apps you pick to your own bot through `https://api.telegram.org` when the PC is idle or locked (only the app's name unless you include the title and text, which Telegram's servers can then read; the bot token is encrypted by Windows for your account); **a value from a web address** makes a plain request to the address you give, hourly and on click, with no cookies; **server commands** run only the commands you wrote, over ssh, after you press Run.

## Network requests

PearlUI+ contacts the internet only in these cases. It sends no account information, no device identifier and no list of your apps, windows or files.

| When | What is requested | From |
|---|---|---|
| **Checking for updates** (when you press "Check for Updates", and automatically if you leave "Check for updates" on) | The latest release information; if you choose to update, the installer file | GitHub (`api.github.com`, `github.com`, `*.githubusercontent.com`) |
| **The Claude Duet widget** (off until you add it) | Anthropic's own web page, as in a browser. PearlUI+ adds nothing to it and reads nothing from it; the sign-in is kept in `%LOCALAPPDATA%\PearUI\duet` and removed when you uninstall | Anthropic (`claude.ai`), and Google, Apple or Microsoft if you sign in with them |
| **Claude usage in the menu bar** (on when Claude Code is on this PC; when the card opens, on refresh, and at most every 30 minutes while Claude Code is in use) | Your Claude usage limits, asked for with the sign-in Claude Code keeps on this PC. The sign-in is not saved or sent anywhere else | Anthropic (`api.anthropic.com`) |
| **The Server widget** (off until you add it; when it opens, once an hour and on a click) | A read-only status check over `ssh`, with the key this PC already uses. Until you choose a server, it uses the first one in your ssh settings (`~/.ssh/config`) | Your own server |
| **Opening the Wi-Fi menu while Windows reports no internet** | Microsoft's connection test page, to find the network's sign-in page | Microsoft (`www.msftconnecttest.com`, not encrypted) |
| **Opening Settings → Support or About** | The list of the developer's other apps, the project's funding links and its contributors | GitHub (`raw.githubusercontent.com`, `api.github.com`) |
| **Opening the wallpaper picker** (Settings → Wallpaper, or the optional step in the welcome tour) | The list of wallpapers, small preview images, and the full image of a wallpaper you pick | GitHub; previews are resized by the image service `wsrv.nl` |
| **Choosing the WhiteSur icon style** (Settings → Dock → App Icons, or Icon → WhiteSur Icon in All Apps) | The list of icon names in the WhiteSur theme, then the picture file of each icon that matches one of your apps. The matching is done on your PC. Your list of apps is not sent, but each picture file requested is named after an icon, so GitHub can see which of those icons were fetched. While WhiteSur or Mixed is chosen, PearlUI+ also looks for icons for new apps when it loads your apps | GitHub (`api.github.com`, `raw.githubusercontent.com`) |
| **Searching macOSicons** (only when you turn on "Pick real macOS icons by hand", add your own API key and press Search in the icon picker) | Your API key and the words you searched for (by default the app's name); then the pictures of the icons shown or chosen | macOSicons (`api.macosicons.com`, `s3-new.macosicons.com`) |
| **Calendar** (only after you add a calendar link) | The calendar file at the private link you pasted (Google, Outlook, iCloud…). The link is kept encrypted for your Windows account and the events are only read | The calendar service the link belongs to (for example Google) |
| **Weather widget** (only while a Weather widget is on the desktop and you set a city; refreshed about every 20 minutes, or every 2 minutes after a failed try) | The city name you typed, then the coordinates the service returned for it, and your display language. No account information and no device identifier | Open-Meteo (`geocoding-api.open-meteo.com`, `api.open-meteo.com`) |
| **Speed Test widget** (only when you click a Speed Test widget on the desktop; it never runs by itself) | A few small requests to measure delay, a download of up to 25 MB and an upload of 8 MB of empty data. No account information, no device identifier and none of your files are sent | Cloudflare (`speed.cloudflare.com`) |
| **Searching the web from PearlUI+ search** (only when you choose "Search the web") | Your search words are sent by your default web browser to the search engine chosen in Settings → Search: Google unless you change it, Bing, DuckDuckGo or an address of your own. Web actions you add yourself open the site you chose | That search engine or site, through your browser |
| **Asking Claude from search, Finder or the right-click menu** (only when the Claude app is installed and you choose "Ask Claude", "Ask Claude About This" or "Start Claude Here") | PearlUI+ sends nothing itself. It opens the Claude app with what you typed, the folder, or the names of the files you selected filled in | The Claude app, which has its own privacy policy |
| **Opening a link** such as a sponsor page or the project page | The page you opened | Your default web browser |

Like any web request, these reveal your IP address and, for some, a program name (`PearUI`) to the server that answers them. They are handled by those services under their own privacy policies:

- Anthropic (Claude usage, Claude Duet): <https://www.anthropic.com/legal/privacy>
- GitHub: <https://docs.github.com/site-policy/privacy-policies/github-general-privacy-statement>
- wsrv.nl (image resizing): <https://wsrv.nl>
- macOSicons: <https://macosicons.com>
- Google (web search, unless you choose another): <https://policies.google.com/privacy>
- Microsoft (Bing): <https://privacy.microsoft.com/privacystatement>
- DuckDuckGo: <https://duckduckgo.com/privacy>
- Open-Meteo (Weather widget): <https://open-meteo.com/en/terms>
- Cloudflare (Speed Test widget): <https://www.cloudflare.com/privacypolicy/>

## Permissions on your PC

PearlUI+ runs as a normal program under your Windows account. It does not need administrator rights, except when you ask it to apply an optional "Windows debloat" or optional-services change in Settings → Performance, which shows the Windows permission prompt first, when you choose Run as Administrator, or when you type `update` in the Terminal. It can start with Windows if you turn that on, and can hide the Windows taskbar if you turn that on. Both can be switched off in Settings.

## Your choices and control

- **Turn things off:** Settings lets you turn off clipboard history, terminal history, file search, automatic update checks and the individual shortcuts.
- **Clear your data:** clear clipboard history from its popup, and terminal history from the terminal or Settings → General.
- **Remove everything:** uninstall PearlUI+ from Windows Settings → Apps. To delete what it left behind, delete the folders `%APPDATA%\PearUI` and `%LOCALAPPDATA%\PearUI`.

## Children

PearlUI+ is a general-purpose desktop tool and is not directed at children. It collects no personal information from anyone.

## Changes to this policy

If PearlUI+ ever starts collecting or sending anything new, this policy will be updated first and the "Last updated" date above will change. Earlier versions are available in the history of this file on GitHub.

## Contact

Questions or concerns about privacy: open an issue at <https://github.com/Googleholic/PearlUI-Plus/issues> (the source code can also be checked there).
