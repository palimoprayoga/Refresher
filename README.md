# Refresher

A small Windows cleaner with a sage green, see-through window. It clears files Windows and your apps no longer need, and uninstalls programs from the same window.

![Refresher cleaner page](docs/cleaner.png)

## What it does

**Cleaner**

| Item | What gets removed |
|---|---|
| Browser cache | Cached files from Chrome, Edge, Brave, Vivaldi, Opera, Opera GX and Firefox. Passwords, history and logins are left alone. |
| Recycle Bin | Everything in the Recycle Bin, on every drive |
| Error reports | Windows Error Reporting files |
| Thumbnails | File Explorer's saved previews |
| Temp files | `C:\Windows\Temp` and `%TEMP%` |
| Update downloads | Windows Update installers already downloaded |
| Prefetch data | `C:\Windows\Prefetch` |

Nothing is selected when the app opens, and it always asks before deleting. Files in use are skipped. **Deleted files can't be recovered.**

**Uninstall a program**

![Refresher uninstall page](docs/uninstall.png)

Lists installed programs from the same place as Control Panel, with Uninstall, Change and Repair, search and sorting.

There is also a **Restart File Explorer** button for a stuck taskbar or desktop, and a transparency slider.

## Requirements

Windows 10 or 11. It uses the .NET Framework 4 that comes with Windows, so there is nothing else to install. Some items need administrator access; the app has a **Run as admin** button for that.

## Build

Run `build.bat`. It uses the C# compiler that ships with Windows and creates `Refresher.exe`.

To build the installer, install [NSIS](https://nsis.sourceforge.io), then run:

```
makensis installer\Refresher.nsi
```

This creates `installer\RefresherSetup.exe`.
