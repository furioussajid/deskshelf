# DeskShelf

<img src="docs/icon.png" width="64" alt="">

A launcher, dock, clock and system monitor for the Windows desktop, in one small app.

![Clock settings with eight styles, colors, fonts and date formats](docs/clock-settings.png)

## Download

Get `DeskShelf-1.0.0-windows.zip` from the [latest release](https://github.com/furioussajid/deskshelf/releases/latest).

Needs 64-bit Windows 10 or 11 with .NET Framework 4, which both already include. It was made and tested on Windows 10.

## Install

1. Extract the whole zip.
2. Run `Install.cmd`. It needs no admin rights. It copies DeskShelf to `%USERPROFILE%\AppLauncher\_app`, starts it and makes it start with Windows.
3. The app has no Windows certificate, so SmartScreen may warn you. Choose **More info**, then **Run anyway**.

To update, run `Install.cmd` from the newer zip. Your shortcuts and settings stay.

To remove it, run `Uninstall.cmd` from the zip. Your shortcut folders stay in `%USERPROFILE%\AppLauncher`.

## Use

| Part | How to open it |
|---|---|
| Launcher | Push the mouse against the left screen edge, press **Ctrl+Alt+Space**, or click the tray icon |
| Dock | Always visible on the desktop. Inside an app, rest the mouse on the small handle at the bottom center, or press **Ctrl+Alt+D** |
| Clock | On the desktop. Drag it to move it, right-click it to customize it |
| System stats | On the desktop |

### Launcher

DeskShelf finds your apps and sorts them into categories such as Games, Media and Office. It looks in the Start menu, the desktop, Steam, Epic Games, Microsoft Store apps, the list of installed programs and game folders. New apps appear by themselves, and shortcuts to removed apps are moved to `_app\removed`.

Each category is a folder in `%USERPROFILE%\AppLauncher`. Move shortcuts between folders, or add your own folder, and the launcher follows. It creates its own shortcuts and leaves the originals alone.

### Dock

The dock shows the shortcuts in `%USERPROFILE%\AppLauncher\Dock`. Pin apps to it from the launcher's right-click menu. An app gets one dot for each open window, and its right-click menu lists those windows by title. In fullscreen apps the dock opens only with **Ctrl+Alt+D**.

### Clock

![The eight clock styles](docs/clock-styles.png)

There are eight styles, with choices for color, font, date format, 12 or 24-hour time, seconds, size, opacity and position. The automatic color follows your wallpaper.

### System stats

<img src="docs/stats.png" width="320" alt="CPU, GPU and memory use with temperatures">

- CPU load and memory work on every PC.
- GPU load and temperature need an NVIDIA card.
- CPU temperature needs an Intel processor and one extra step, below.

## CPU temperature (optional)

Windows does not let normal apps read the processor's temperature, so this uses a small helper with admin rights. DeskShelf itself never runs as admin.

1. Install the [PawnIO](https://pawnio.eu) driver.
2. In the DeskShelf tray menu, choose **Set up CPU temperature...** and accept the Windows prompt.

This copies the helper to `C:\Program Files\DeskShelf` and adds a scheduled task named `DeskShelf Sensors`. To undo it, run `disable-cpu-temp.cmd` in `%USERPROFILE%\AppLauncher\_app`.

If Core Temp is running, DeskShelf can read the temperature from it instead.

## Privacy

DeskShelf has no accounts or analytics and makes no network requests. Settings and shortcuts are plain files in `%USERPROFILE%\AppLauncher`.

## Build from source

Run `src\build.cmd`. It uses the C# compiler that comes with Windows, so there is nothing to install. The result is in `dist\DeskShelf`.

| Path | Contents |
|---|---|
| `src/DeskShelf.cs` | The whole app (C# 5 and WPF) |
| `src/sensor/` | CPU temperature helper and its setup scripts |
| `src/Install.cmd`, `src/Uninstall.cmd` | Scripts that go into the zip |

To test without touching your own setup, set `DESKSHELF_ROOT` to an empty folder before running `Install.cmd` and `DeskShelf.exe`.

Changes are listed in [CHANGELOG.md](CHANGELOG.md).

## License

DeskShelf is under the [MIT license](LICENSE).

`src/sensor/IntelMSR.bin` is an unmodified module from [PawnIO.Modules 0.2.12](https://github.com/namazso/PawnIO.Modules/releases/tag/0.2.12) and is under the [LGPL 2.1](src/sensor/IntelMSR-LICENSE.txt). Its source is in that project.
