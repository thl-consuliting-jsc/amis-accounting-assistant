@echo off
setlocal
set "ROOT=C:\inetpub\wwwroot\HUNG_TEST\0.App\THL-VPS-AutoDeploy"
net session >nul 2>&1
if errorlevel 1 (
  echo Dang xin quyen Administrator...
  powershell.exe -NoProfile -Command "Start-Process -FilePath '%~f0' -Verb RunAs"
  exit /b
)
if not exist "%~dp0Payload\ThlHook.dll" (
  echo [LOI] Hay giai nen het file ZIP truoc roi chay lai.
  pause
  exit /b 1
)
if not exist "%ROOT%\..\Server\AmisAssistant.Server.dll" (
  echo [LOI] May nay khong co web THL. Chi chay tren VPS.
  pause
  exit /b 1
)
if /i not "%~dp0"=="%ROOT%\" (
  echo Dang chep bo cai vao %ROOT%
  robocopy "%~dp0." "%ROOT%" /E /R:2 /W:1 /NFL /NDL /NJH /NJS >nul
  if errorlevel 8 (
    echo [LOI] Khong chep duoc bo cai.
    pause
    exit /b 1
  )
)
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%ROOT%\Install.ps1"
if errorlevel 1 (
  echo [LOI] Xem thong bao tren.
  pause
  exit /b 1
)
echo [OK] Da cai tu dong cap nhat THL.
pause
