# Refresher

A small Windows cleaner with a clear glass window. It clears files Windows and your apps no longer need, and uninstalls programs from the same window.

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

**Also in the window**

- **Restart File Explorer** fixes a stuck taskbar or desktop.
- **Transparency** makes the glass clearer or darker.
- **Blur** softens whatever is behind the window.

## Requirements

Windows 10 or 11. It uses the .NET Framework 4 that comes with Windows, so there is nothing else to install. Some items need administrator access; the app has a **Run as admin** button for that.

## How to install

1. Download `RefresherSetup.exe` from [Releases](https://github.com/palimoprayoga/Refresher/releases/latest).
2. Double-click it and follow the steps.

The installer is not code-signed, so Windows may show "Windows protected your PC". Click **More info**, then **Run anyway**.

To remove Refresher, open **Settings > Apps** and uninstall it there.

## Build it yourself

1. Click **Code**, then **Download ZIP**, and extract it.
2. Double-click `build.bat`. It uses the C# compiler that ships with Windows. Wait for `Selesai: Refresher.exe` ("Done").
3. Run `Refresher.exe`. It works without installing.

To make the installer too, install [NSIS](https://nsis.sourceforge.io), then right-click `installer\Refresher.nsi` and choose **Compile NSIS Script**.

## Credits

Text is set in [Figtree](https://github.com/erikdkennedy/figtree), included under the [SIL Open Font License](fonts/OFL.txt).
