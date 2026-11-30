@echo off
chcp 65001 >nul
title Bot Unit Test & Parity Check (xUnit)
cd /d "%~dp0"
dotnet test FdiEInvoice.Tests\FdiEInvoice.Tests.csproj --verbosity normal
pause
