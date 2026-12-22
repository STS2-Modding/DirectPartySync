@echo off
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0Recover-SafeMode.ps1" %*
pause
