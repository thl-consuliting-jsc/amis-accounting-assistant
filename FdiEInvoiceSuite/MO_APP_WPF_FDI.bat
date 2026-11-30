@echo off
chcp 65001 >nul
title FDI E-Invoice Pro (C# WPF + PostgreSQL)
cd /d "%~dp0"
dotnet run --project FdiEInvoice.Wpf\FdiEInvoice.Wpf.csproj
pause
