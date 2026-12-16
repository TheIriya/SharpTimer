@echo off
setlocal
powershell.exe -NoLogo -NoProfile -ExecutionPolicy RemoteSigned -File "%~dp0scripts\Hud-Workshop.ps1" %*
exit /b %errorlevel%
