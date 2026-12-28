# TV Gaming

A small Windows launcher that moves your PC gaming to the TV and brings you back to your monitor.

One press (button, hotkey or controller) and:

- the TV becomes the only active screen, in 4K if it supports it, otherwise in its best resolution
- the sound goes to the TV
- Steam Big Picture opens

One more press and Big Picture closes, your monitors come back as they were, the TV is disabled in Windows and the sound returns to your usual output.

The interface is in English or French.

## Requirements

- Windows 11, 64-bit. Windows 10 may work but has not been tested.
- Steam
- A TV connected to the PC and turned on. The program does not power the TV on or off.
- Optional: an Xbox-type controller

## Install

There is nothing to download besides the source. The program is built with the compiler that ships with Windows.

1. Download or clone this repository.
2. In that folder, run:

   ```powershell
   powershell -ExecutionPolicy Bypass -File build.ps1
   ```

3. Start `TV Gaming.exe` and choose your TV from the list.

## Use

| Action | To the TV | Back to the monitor |
| --- | --- | --- |
| Window or tray icon | Play on the TV | Back to the monitor |
| Keyboard | Ctrl+Alt+F10 | Ctrl+Alt+F10 |
| Controller | Hold View + Menu until it vibrates, then let go | Same |
| Steam | | Exit Big Picture |

Closing the window keeps the program in the notification area. To stop it, right-click its icon and choose Quit.

## Options

- **Turn off the monitor while playing**: on by default. When off, the monitor stays on next to the TV.
- **120 Hz**: you confirm the picture the first time. Without an answer it goes back to 60 Hz.
- **Start with the controller**, **Start with Windows**
- **Ask to start when the TV turns on**: a question appears for 30 seconds. Without an answer, nothing starts.
- **Set the resolution of listed games**: some games keep the resolution of the monitor. For the games in `games.ini`, the program writes the resolution of the TV in their settings, then puts the original values back. A backup is made first. This only works with Unreal Engine games that have a `GameUserSettings.ini` file. Use **Edit list...** to add yours.

## What it changes on your PC

During TV mode, then restored:

- active screens, resolution and scale of the TV (100%)
- default sound output
- the Xbox button no longer opens the Game Bar, and a running Game Bar is closed
- the Alt+Tab that Steam simulates from the controller is blocked; your keyboard is not affected

Good to know:

- After TV mode, the TV is always disabled in Windows, even if it was part of your desktop before. Once you have used TV mode, this is also checked when the program starts and when the PC wakes up.
- If the PC crashes during TV mode, screens and sound are restored at the next sign-in.
- Settings and the log are in `%LOCALAPPDATA%\TV Gaming`. For a portable install, put an empty `settings.ini` next to the program.
- The program makes no network connection.

## Known limits

- The program is not signed, so Windows SmartScreen may show a warning. An antivirus may also react to the keyboard hook used to block the simulated Alt+Tab.
- It was developed and tested on a single PC, with one monitor and a 4K TV. Setups with several monitors or a 1080p TV were only checked with simulated data.
- The controller shortcut is made for Xbox-type controllers. PlayStation controllers will probably not work with it.
- Holding View + Menu can briefly open the Steam menu.
- Two screens with exactly the same name cannot be told apart in the list.

## Reporting a problem

Attach `log.txt`. You can also run this, which writes `check.txt` and pictures of the window in the folder you give:

```powershell
& ".\TV Gaming.exe" --check "C:\some\folder"
```

It does not switch screens or sound. Both files contain the names of your screens and sound outputs.

## License

[MIT](LICENSE). This project is not affiliated with Valve or Microsoft.
