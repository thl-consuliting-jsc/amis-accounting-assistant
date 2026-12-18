@echo off
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0Update-Runner.ps1"
if errorlevel 1 echo Update failed. Check Logs\deploy.log and the error above.
pause
