# SharkHub

An open-source, G Hub-style control panel for the **Attack Shark X11** wireless mouse. Remap buttons, set DPI stages, change the LED, switch profiles per game, run macros and Lua scripts, and see the battery in the tray.

Made by **mzeera** (Discord: `8gwg`).

> SharkHub is an independent project. It is not made, endorsed or supported by Attack Shark or Logitech. "Attack Shark" and "G Hub" are trademarks of their owners.

## Why it exists

The official Attack Shark software has no per-game profiles, no macros that run when you release a button, and no scripting. SharkHub adds those, and keeps the parts that matter for safety: settings go to the mouse's own memory where possible, and anything that runs on the PC turns itself off when an anti-cheat is running.

## Download

Get the zip from the [Releases](../../releases) page, unpack it anywhere and run `SharkHub.exe`.

Requirements:

- Windows 10 or 11, 64-bit
- [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0)
- Microsoft Edge WebView2 Runtime (already on Windows 11 and on most Windows 10 installs)
- An Attack Shark X11 on its 2.4 GHz dongle or a USB cable

## What it does

| Tab | What you can do |
| --- | --- |
| Buttons | Click a numbered pin on the mouse photo, then pick the action: keyboard key, media key, mouse button, DPI action, macro or Lua script. |
| DPI | Up to five stages, each with a color. Pick the starting stage, polling rate (125 to 1000 Hz), angle snapping and ripple control. |
| Light | Off, fixed color, breathing, rainbow and DPI-colored effects, with brightness and speed. |
| Macros | Record keys with real timings or build a macro by hand. Each step shows when it fires, how long the key is held and how long until the next step. Triggers: on press, on release, while held, toggle. |
| Script Lua | G Hub-compatible API. Write `OnEvent(event, arg)` and use `PressKey`, `PressAndReleaseKey`, `MoveMouseRelative`, `Sleep` and the rest. Includes example scripts. |
| Settings | Anti-cheat list, safe mode, sleep timers, debounce, tray battery icon, backup and restore. |

Profiles belong to a game. Add a game from the profile menu and SharkHub switches to its profile, DPI included, when that game is in front. With no game open it uses the Desktop profile.

The tray icon shows the battery percentage. SharkHub keeps running in the tray when you close the window.

## How it works

- **On the mouse.** Button maps, DPI, LED, polling rate and sleep settings are written to the X11 over HID (`SharkHub.Core/X11Mouse.cs`, `Payloads.cs`). They keep working with SharkHub closed. The protocol notes are in [docs/PROTOCOL.md](docs/PROTOCOL.md).
- **On the PC.** Macros and Lua scripts are played by SharkHub with `SendInput`. A button with a macro keeps its normal click: the mouse is left alone and SharkHub only watches the button through Raw Input, so right-click still works while its on-release macro runs. The wheel and DPI buttons cannot be watched this way, so giving them a macro replaces their normal function.
- **Lua.** Scripts run in [MoonSharp](https://www.moonsharp.org/) in a coroutine with an instruction limit, so a script can not freeze the app. Only the G Hub functions listed above exist: no file or network access.
- **Interface.** A WebView2 window showing local HTML, CSS and JavaScript in `SharkHub/wwwroot`, talking to the C# side through a small message bridge in `MainForm.cs`.

## Safety

- **Anti-cheat guard.** Every 2 seconds SharkHub looks for known anti-cheat processes (Vanguard, FACEIT, EasyAntiCheat, BattlEye and others, editable in Settings). While one runs, macros, Lua and Raw Input stop, and buttons fall back to the mouse's own actions. DPI, button maps and LED keep working because they live in the mouse. **This is a convenience, not a guarantee.** Using automation in online games can get you banned. Check each game's rules.
- **Backup first.** Before the first write SharkHub saves the mouse settings to `%APPDATA%\SharkHub\backups`. Settings has **Restore** and **Factory reset**, and the CLI can do the same.
- **No firmware flashing.** SharkHub never writes the report that reboots the mouse into its bootloader.
- **No onboard macros.** Writing a macro into the mouse's own memory froze one X11 until it was unplugged and restored, so that feature is disabled. Macros run from SharkHub instead.
- **No network, no telemetry.** SharkHub does not connect to the internet. Config lives in `%APPDATA%\SharkHub\config.json`.

This is reverse-engineered software tested on one mouse. Use it at your own risk.

## Recovery CLI

`sharkhub-cli.exe` ships in the zip, in the `cli` folder.

| Command | Does |
| --- | --- |
| `selftest` | Checks the packing code, no mouse needed |
| `probe` | Reads what the mouse reports |
| `diag` | Reads the main settings reports and prints them |
| `backup` | Saves the current mouse settings to a JSON file |
| `restore [file]` | Writes a backup back to the mouse: the oldest one, or the file you name |
| `reset` | Writes factory-like defaults |
| `listen [sec]` | Prints button and battery events |

If the mouse stops responding: unplug the dongle and the cable, turn the mouse off and on, then run `sharkhub-cli restore`. The official Attack Shark software also works as a last resort.

## Build from source

```
git clone https://github.com/000shell/SharkHub
cd SharkHub
dotnet publish SharkHub/SharkHub.csproj -c Release -r win-x64 --self-contained false -o dist
dotnet publish SharkHub.Cli/SharkHub.Cli.csproj -c Release -r win-x64 --self-contained false -o dist/cli
```

Needs the .NET 8 SDK. Publish the app and the CLI to separate folders, because they share `SharkHub.Core.dll`.

```
SharkHub/        WinForms + WebView2 shell, tray icon, UI (wwwroot)
SharkHub.Core/   HID protocol, profiles, macro engine, Lua host, anti-cheat guard
SharkHub.Cli/    diagnostics and recovery
docs/            protocol notes
```

## Credits and licenses

- Created by **mzeera** (Discord: `8gwg`). MIT license, see [LICENSE](LICENSE).
- HID report layout started from [HarukaYamamoto0/attack-shark-x11-driver](https://github.com/HarukaYamamoto0/attack-shark-x11-driver) (MIT), then was checked on the real mouse and the official software.
- [MoonSharp](https://github.com/moonsharp-devs/moonsharp) (BSD-3-Clause) runs the Lua scripts.
- [Microsoft.Web.WebView2](https://www.nuget.org/packages/Microsoft.Web.WebView2) draws the interface.
- [Nunito](https://fonts.google.com/specimen/Nunito) (SIL Open Font License 1.1) is used for the tray icon number.
- The photos of the X11 in `SharkHub/wwwroot/img` are Attack Shark product images, included only to show the mouse in the UI. They stay the property of Attack Shark and will be removed on request.
