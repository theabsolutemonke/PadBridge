# PadBridge

By theabsolutemonke

Makes DirectInput/HID controllers work as Xbox 360 (XInput) controllers on Windows. It runs quietly in the system tray.

## Install
1. Install [ViGEmBus](https://github.com/nefarius/ViGEmBus/releases) (required).
2. Install [HidHide](https://github.com/nefarius/HidHide/releases) (recommended, stops games seeing two controllers).
3. Download `PadBridge.exe` from this repo's **Releases** page and run it. Keep it in a permanent folder.

PadBridge asks for administrator rights. Windows SmartScreen may warn you because the app is unsigned.

## Edit binds
Double-click the tray icon. Click a bind, then press the input on your controller. If a stick is wrong or dead, use **Set left stick** or **Set right stick**. Click **Save**.

## Build it yourself
Run `build.bat`. It uses the C# compiler included with .NET Framework 4.

## Uninstall
Untick **Start with Windows** in the tray menu, choose **Exit**, then delete the exe and `%APPDATA%\PadBridge`.

## Notes
ViGEmBus is no longer updated by its author. PadBridge is not affiliated with Microsoft or Nintendo.
