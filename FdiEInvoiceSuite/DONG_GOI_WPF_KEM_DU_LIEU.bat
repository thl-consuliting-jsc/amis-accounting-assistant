@echo off
setlocal EnableExtensions DisableDelayedExpansion
chcp 65001 >nul
title Dong goi WPF kem du lieu hien tai
cd /d "%~dp0"

where powershell.exe >nul 2>&1
if errorlevel 1 (
    echo Khong tim thay Windows PowerShell.
    goto :fail
)
where dotnet >nul 2>&1
if errorlevel 1 (
    echo Can cai .NET SDK 10 de build ung dung.
    goto :fail
)

echo [1/2] Build WPF Windows x64...
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0build-portable.ps1" -StageOnly
if errorlevel 1 goto :fail

echo [2/2] Sao chep du lieu hien tai va tao ZIP...
if "%~1"=="" (
    powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0build-portable-with-data.ps1"
) else (
    powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0build-portable-with-data.ps1" -SourceDirectory "%~1"
)
if errorlevel 1 goto :fail

echo.
echo ZIP: "%~dp0..\publish\FdiEInvoice-Pro-with-data-win-x64.zip"
echo Hoan tat. Giai nen toan bo ZIP roi chay FdiEInvoiceWpf.exe.
pause
exit /b 0

:fail
echo.
echo Dong goi that bai. Xem loi o tren.
pause
exit /b 1
