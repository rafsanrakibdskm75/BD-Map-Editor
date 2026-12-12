@echo off
REM Rebuild Windows exe on your PC (Godot 4.4 .NET + .NET 8 SDK needed)
set GODOT=Godot_v4.4-stable_mono_win64.exe
if not exist "%GODOT%" (
  echo Put Godot 4.4 .NET exe path in GODOT variable first.
  pause & exit /b 1
)
"%GODOT%" --headless --path . --export-release "Windows Desktop" ..\BDMapEditor-Windows\BDMapEditor.exe
echo Done: ..\BDMapEditor-Windows\BDMapEditor.exe
pause
