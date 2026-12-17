@echo off
setlocal
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "C:\inetpub\wwwroot\HUNG_TEST\0.App\THL-VPS-AutoDeploy\Deployment\Poll.ps1" -CheckOnly
if errorlevel 1 echo [LOI] Kiem tra C:\inetpub\wwwroot\HUNG_TEST\0.App\THL-VPS-AutoDeploy\Logs\deploy.log
pause
