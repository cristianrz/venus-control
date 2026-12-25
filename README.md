# Venus Control

A small Windows app for the wired UtechSmart Venus 16400 DPI MMO mouse (USB `04D9:FC55`). It replaces the vendor software for everyday use.

![Customize page](docs/customize.png)

This is an unofficial project. It is not connected to UtechSmart, Holtek or Razer.

## What it does

- Set every button to a click, key, shortcut, macro, rapid fire, media key, or DPI/profile action
- Switch between the five profiles from the app or the mouse, and name them
- Set DPI stages, polling rate and lighting for each profile
- Record and edit macros (20 macros, 66 steps each, delays included)
- Back up and restore everything on the mouse
- Runs from the tray when minimized

Each save writes only what changed, reads it back to check it, and first stores a backup in `Documents\Venus Control\Backups`.

## Requirements

- 64-bit Windows 10 or 11
- The mouse plugged in by cable
- The vendor software closed, because it can overwrite changes

## Build

No downloads are needed. The script uses the C# compiler that comes with Windows.

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
```

This makes `VenusControl2.exe` in this folder.

## Tests

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1 -Tests
.\tests\Tests.exe logic .\tests\sample.venus
.\tests\Tests.exe ui .\tests\sample.venus .\tests\out
```

These three use the connected mouse. They change it for a moment and then put it back, so make a backup first:

```powershell
.\tests\Tests.exe live
.\tests\Tests.exe device
.\tests\Tests.exe rates
```

## Files

| File | What it holds |
|---|---|
| `src/Hid.cs` | Windows HID access |
| `src/Mouse.cs` | Reading from and writing to the mouse |
| `src/Model.cs` | Memory layout, button actions, macros, key codes |
| `src/App.cs`, `src/MacroPage.cs`, `src/Window.xaml` | The window |
| `assets/make-icon.ps1` | Draws the icon |

## Protocol notes

Everything is sent as HID feature reports to the interface with usage page `0xFFA0`.

| Command | Meaning |
|---|---|
| `02 F2 lo hi len` | Read. The answer is report 2 (up to 8 bytes) or report 3 (up to 56), with data at offset 8 |
| `02/03 F3 lo hi len 00 00 00 data` | Write |
| `02 F1 02 mask` | Apply. A save sends `10 04 01 02 08` |

| Address | Contents |
|---|---|
| `0x2C` | Active profile, 0 to 4. After writing it, send apply `01 04 02 08`, or the light and settings do not change |
| `0x32 + 2p` | Polling interval in ms for profile p: 8, 4, 2 or 1 |
| `0x40, 0x100, 0x1B0, 0x260, 0x310` | Profiles: DPI stages, then 20 buttons of 4 bytes at `+0x42` |
| `0x448 + 8p` | Lighting: `80 R G B mode speed type brightness` |
| `0x478 + 200n` | Macros, up to 66 steps of 3 bytes: `84 key 00` press, `04 key 00` release, `06 lo hi` delay in ms |

**Do not use command `F5` to set the polling rate.** `F5 00` pauses the mouse and `F5 01` resumes it. Any other value freezes the mouse until it is plugged in again.

## Known limits

- Mouse clicks inside macros are not supported, because their format is not known
- Three lighting effects are only called "Effect 3", "Effect 4" and "Effect 5"
- Profile and macro names are stored on the PC, not on the mouse
- Only tested on one mouse

## Credits

- The command framing follows [Es00bac's Linux utility](https://github.com/Es00bac/UtechSmart-Venus-Pro-Linux-MMO-Mouse-Utility) (MIT license)
- The Roboto font is by Google, under the Apache License 2.0 (see `assets/fonts/NOTICE.txt`)
