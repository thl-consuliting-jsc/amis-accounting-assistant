@echo off
setlocal
cd /d "%~dp0"
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0Install.ps1"
if errorlevel 1 (
  echo [LOI] Chay Run as administrator va kiem tra thong bao tren.
  pause
  exit /b 1
)
echo [OK] Da cai tu dong cap nhat THL.
pause
