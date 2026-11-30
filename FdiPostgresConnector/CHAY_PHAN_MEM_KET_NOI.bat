@echo off
chcp 65001 >nul
title FDI Postgres Connector - Ket Noi May A
color 0b

echo =======================================================================
echo          PHẦN MỀM KẾT NỐI & ĐỒNG BỘ POSTGRESQL MÁY A
echo                   Dự án Trợ lý Kế toán AMIS
echo =======================================================================
echo.
echo [*] Đang khởi động máy chủ kết nối nội bộ...
echo [*] Trình duyệt Web sẽ tự động mở sau 2 giây tại: http://localhost:5050
echo.

cd /d "%~dp0"
python app.py

pause
