@echo off
chcp 65001 >nul
title FDI E-Invoice Standalone (C# .NET 10)
color 0b

echo =======================================================================
echo       APP C# ĐỘC LẬP: TRA CỨU & ĐỒNG BỘ HÓA ĐƠN ĐIỆN TỬ CHUẨN FDI
echo =======================================================================
echo.
echo [*] Đang khởi động server tại http://localhost:5150 ...
echo.

cd /d "%~dp0"
dotnet run

pause
