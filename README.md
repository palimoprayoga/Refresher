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

## How to install

There is no ready-made download yet, so you create the app from the code. It takes a few clicks and no coding.

**1. Get the app**

1. On this page, click **Code**, then **Download ZIP**.
2. Extract the ZIP file.
3. Open the extracted folder and double-click `build.bat`. If Windows shows a security warning, that is because the file came from the internet.
4. Wait for `Selesai: Refresher.exe` ("Done"), then press any key.

`Refresher.exe` is now in the same folder. Double-click it to use Refresher without installing anything.

**2. Make an installer (optional)**

Do this if you want Refresher installed like any other program.

1. Install [NSIS](https://nsis.sourceforge.io) with its default settings.
2. Open the `installer` folder, right-click `Refresher.nsi` and choose **Compile NSIS Script**. On Windows 11 it may be under **Show more options**.
3. Double-click the new `RefresherSetup.exe` in the same folder and follow the steps.

If you prefer the command line, run this from the main folder instead of step 2:

```
"C:\Program Files (x86)\NSIS\makensis.exe" installer\Refresher.nsi
```

**Uninstall**

If you used the installer, remove Refresher from **Settings > Apps**. If you only ran `Refresher.exe`, delete the folder.
