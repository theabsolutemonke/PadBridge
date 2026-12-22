# PadBridge

By theabsolutemonke

Makes DirectInput/HID controllers work as Xbox 360 (XInput) controllers on Windows. It runs quietly in the system tray.

## Install
1. Install [ViGEmBus](https://github.com/nefarius/ViGEmBus/releases) (required).
2. Install [HidHide](https://github.com/nefarius/HidHide/releases) (recommended, stops games seeing two controllers).
3. Download `PadBridge.exe` from this repo's **Releases** page and run it. Keep it in a permanent folder.

PadBridge asks for administrator rights. Windows SmartScreen may warn you because the app is unsigned.

## Edit binds
Double-click the tray icon. The controller diagram shows where every button is bound and lights up as you press. Click a bind or a diagram label, then press the input on your controller. Click **Save**.

## Sticks
- Walking when you should be running? Click **Calibrate sticks** with your hands off the sticks, roll both around their edges a few times, then click **Done calibrating** and **Save**.
- Still short of full speed? Lower **Full tilt at %**.
- If a stick is wrong or dead, use **Set left stick** or **Set right stick**.

## Features
- **Game profiles:** open Edit binds, click **Browse...** and pick the game's .exe, then Save.
- **Back buttons:** bind each one and choose what it presses (only works if Windows sees the button).
- **Turbo:** right-click a bind.
- **Update notice:** PadBridge asks GitHub for the latest version when it starts.

## Rumble
Game vibration works on the Switch 2 Pro Controller over USB only, and is experimental. Choose **Advanced**, then **Test rumble** in the tray menu to check it. The packet format follows SDL's Switch 2 driver (zlib license).

## Build it yourself
Run `build.bat`. It uses the C# compiler included with .NET Framework 4.

## Uninstall
Untick **Start with Windows** in the tray menu, choose **Exit**, then delete the exe and `%APPDATA%\PadBridge`.

## Notes
ViGEmBus is no longer updated by its author. PadBridge is not affiliated with Microsoft or Nintendo.
