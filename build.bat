@echo off
setlocal
rem PadBridge runs as admin, so closing it needs admin too
net session >nul 2>&1
if errorlevel 1 (
  powershell -NoProfile -Command "Start-Process -FilePath '%~f0' -Verb RunAs"
  exit /b
)
cd /d "%~dp0"
taskkill /f /im PadBridge.exe >nul 2>&1
timeout /t 2 /nobreak >nul
set CSC=%windir%\Microsoft.NET\Framework64\v4.0.30319\csc.exe
if not exist "%CSC%" (
  echo Could not find csc.exe at %CSC%
  pause
  exit /b 1
)
"%CSC%" /nologo /target:winexe /platform:x64 /optimize+ /out:PadBridge.exe /win32icon:PadBridge.ico /win32manifest:PadBridge.manifest /r:System.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll PadBridge.cs
if errorlevel 1 (
  echo.
  echo Build failed.
  pause
  exit /b 1
)
echo.
echo Built PadBridge.exe
echo Run it once (it will ask for admin once). It then lives in the tray and starts with Windows.
pause
