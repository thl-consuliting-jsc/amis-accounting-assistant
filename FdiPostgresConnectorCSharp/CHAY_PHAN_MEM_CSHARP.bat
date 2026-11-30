@echo off
chcp 65001 >nul
title FDI Postgres Connector (C# .NET 10) - Ket Noi May A
color 0b

echo =======================================================================
echo       PHẦN MỀM KẾT NỐI & ĐỒNG BỘ POSTGRESQL MÁY A (C# .NET 10)
echo                   Dự án Trợ lý Kế toán AMIS
echo =======================================================================
echo.
echo [*] Đang khởi động ứng dụng C# ASP.NET Core...
echo [*] Trình duyệt Web sẽ tự động mở tại: http://localhost:5050
echo.

cd /d "%~dp0"
dotnet run --no-build

pause
