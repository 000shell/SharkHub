# Changelog

## 1.0.0

First public release.

- Button remapping stored on the mouse (left, right, middle, side buttons, wheel, DPI button), including keys, media keys and DPI actions.
- DPI stages with a color per stage, polling rate, angle snapping and ripple control.
- LED effects and colors, written to the mouse.
- Per-game profiles: SharkHub watches the foreground game and switches the profile, DPI included.
- Macros played by SharkHub, with triggers on press, on release, while held and toggle. The button keeps its normal click while the macro runs.
- Lua scripting with the G Hub API (`OnEvent`, `PressKey`, `MoveMouseRelative`, `Sleep`, ...), run in a MoonSharp sandbox.
- Anti-cheat guard: macros, Lua and Raw Input stop while a known anti-cheat process is running.
- Battery percentage icon in the system tray.
- Automatic backup of the mouse settings before the first write, plus Restore and Factory reset.
- `sharkhub-cli` for diagnostics and recovery.
