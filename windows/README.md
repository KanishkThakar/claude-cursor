# Claude Cursor for Windows

Same idea, same commands as the Mac version: an orange **"Claude"** arrow that lives inside the one window Claude is working in, while you keep your own mouse and keyboard.

## One-click install

**Option A: one line** (PowerShell, no admin):

```powershell
irm https://raw.githubusercontent.com/KanishkThakar/claude-cursor/main/windows/install.ps1 | iex
```

**Option B: double-click.** Download **[ClaudeCursor-windows.zip](https://github.com/KanishkThakar/claude-cursor/releases/latest/download/ClaudeCursor-windows.zip)**, unzip it and double-click **`install.cmd`**.

The installer:
1. copies the files to `%LOCALAPPDATA%\Programs\ClaudeCursor` and builds `claude-ghost.exe` with the C# compiler that already ships with Windows 10/11 (no Visual Studio, no .NET SDK);
2. adds `claude-cursor` to your user `PATH`;
3. installs the Claude Code skill to `%USERPROFILE%\.claude\skills\claude-cursor`;
4. opens Notepad and runs a live demo inside it.

Flags: `install.cmd -NoSkill`, `-NoDemo`, `-Uninstall`.

## Demo

![Claude Cursor and claude-control on Windows](../docs/demo-windows.gif)

## Try it

```powershell
claude-cursor start --app notepad          # appears inside Notepad's window
claude-cursor say "Claude · reading"
claude-cursor click 600 400                # global screen pixels
claude-cursor demo
claude-cursor stop
```

Background computer use with `claude-control` (UI Automation, never touches your mouse):

```powershell
claude-control ui --app notepad
claude-control type e1 "Hello from Claude"
claude-control click e20
claude-control read e1
```

See `claude-control help` and `claude-control browser help` for screenshots, websites, scrolling and waiting. `claude-control doctor` checks the setup.

`--app` matches the process name (`notepad`, `winword`, `chrome`) or the window title (`Calculator`). Works from cmd, PowerShell and Git Bash (the shell Claude Code uses on Windows).

## How it works

| File | Purpose |
|---|---|
| `ghost.cs` | The overlay: a per-pixel-alpha layered window (`WS_EX_LAYERED \| TRANSPARENT \| NOACTIVATE \| TOOLWINDOW`) drawn with GDI+ at 60 fps |
| `claude-cursor.ps1` | Controller: `start` / `attach` / `move` / `click` / `say` / `demo` / `find` / `stop` / `status` |
| `control.cs`, `claude-control.ps1` | `claude-control`: background computer use through the native IUIAutomation COM API |
| `pixels.cs` | Screenshots of covered windows (`PrintWindow`), clicks and typing by window message, sessions, log, `doctor` |
| `browser.cs` | Chrome and Edge over the DevTools protocol, without an extension |
| `claude-cursor.cmd`, `claude-cursor`, `claude-control.cmd`, `claude-control` | Wrappers for cmd/PowerShell and Git Bash |
| `install.ps1`, `install.cmd` | One-click installer |

- **Window-bound:** the overlay keeps itself directly above the target window and nothing else. It is not *owned* by it, because that would link the two programs' input and take focus. Other windows cover it; it follows moves and resizes (frame from `DWMWA_EXTENDED_FRAME_BOUNDS`); it hides when the target is minimised, closed or cloaked on another virtual desktop.
- **Never takes over:** click-through, never activated, no taskbar button. Your pointer is never moved.
- **DPI aware:** per-monitor v2, so coordinates are physical pixels, the same as UI Automation `BoundingRectangle`.
- **State:** `%LOCALAPPDATA%\claude-ghost\state.txt`, same `x|y|label|click|stamp|hwnd` format as macOS. Named sessions use `sessions\NAME\` in the same folder.

## Limits

- **Smart App Control:** when it is on, Windows blocks these programs because they are built on your PC without a signature. The commands say so. The fix is a signed release.
- **Covered windows:** screenshots, `click`, `type` and most `clickat` clicks work while another window covers the app. Some apps ignore a `clickat` on the covered part itself; the command warns when that applies.
- **Key combinations** such as Ctrl+S can't be sent to a desktop app in the background. Use its menu or button. They do work in `browser`.
- **Focus:** nothing here needs the foreground. A few programs still bring themselves forward (Chrome does for a confirm box); your previous window is then put back at once, unless you have used the mouse or keyboard since.
- **Minimised windows** have no picture. `shot --restore` reopens one behind your other windows.
- **Browser profiles** live in `%LOCALAPPDATA%\claude-ghost\browsers` and hold whatever you sign in to there. While one is open, other programs running under your Windows account could control it too. `browser close` ends that; delete the folder to forget it.
- **Reduced motion:** the cursor follows the Windows "Animation effects" setting. `CLAUDE_CURSOR_MOTION=full` or `reduced` overrides it.
- **Log:** `claude-control log on` records actions on this PC, never the typed text.

## Tests

`.github\tests\windows-tests.ps1 desktop` and `browser` run against real windows and check that the pointer and the foreground window never change.
