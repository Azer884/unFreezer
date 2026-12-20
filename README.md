# unFreezer

Auto clicker for Windows 10/11. Single file, no install: `dist\unFreezer.exe`.

## Binds (for games)
Open the **Binds** tab. Each bind = a **trigger** (any key or mouse button, including Mouse 4/5) that runs an **output** (LMB/RMB/MMB, Mouse 4/5 or any key) over and over.
- Click the Trigger or Output button, then press the key or mouse button you want. Esc cancels.
- **Toggle**: press once to start, again to stop. **Hold**: runs only while the trigger is held.
- **ms between clicks** is the delay between each click/press. Add **random ± ms** and **hold ms** if you like.
- Several binds run at the same time, for example F9 toggles an LMB clicker and Mouse 4 held spams `E`.
- Optional **Only in** field: the bind runs only while the active window title contains that text (use the game name).
- Binds work in the background and inside fullscreen games. Keys are sent as hardware scancodes. Mouse clicks go to the current cursor position and never move it.
- Default bind: F9 toggles an LMB clicker at 50 ms. F6, F7, F8 are app hotkeys, so avoid them as triggers.
- Games that run as administrator need unFreezer elevated (Settings > Restart as administrator).

## Other modes (sidebar)
- **Clicker**: interval (h/m/s/ms) + random ± ms, left/right/middle, single/double/triple, click / hold-down / release, hold time, repeat forever / N times / N seconds, current cursor or fixed X/Y (pick on screen), jitter px.
- **Sequence**: ordered list of points (X, Y, button, type, wait). Add by clicking the screen, reorder, loop N times / forever / for a duration.
- **Recorder**: record mouse + keyboard (optional mouse movement), replay with speed multiplier and loops, save/load `.ufm` files.
- **Keyboard**: repeat a key or combo (e.g. Ctrl+C) with interval, hold time, random offset, repeat limit.
- **Settings**: remappable global hotkeys, always on top, tray options, named profiles, restart as administrator.

## Safety (all modes)
Start delay, fail-safe (slam the cursor into the top-left corner to stop), "only run while window title contains ...", emergency stop hotkey.

## Default hotkeys (work in the background)
| Key | Action |
|---|---|
| F6 | Start / stop |
| F7 | Record on / off |
| F8 | Capture cursor position (Sequence tab: add point; otherwise set fixed position) |
| Ctrl+Shift+F12 | Emergency stop |

## Notes
- Windows blocks input to programs running as administrator. Use Settings > Restart as administrator for those.
- Games that hide or lock the cursor, or use anti-cheat, may ignore injected input.
- Settings are stored in `%APPDATA%\unFreezer\settings.json`.

## Build
`dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o dist`
