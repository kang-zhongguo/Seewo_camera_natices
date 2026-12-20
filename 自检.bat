@echo off
setlocal
chcp 65001 >nul
cd /d "%~dp0"
title Seewo Camera Notice - Self Check

rem ---- self elevate (silent on this machine) ----
net session >nul 2>&1
if %errorlevel% neq 0 (
    powershell -NoProfile -Command "Start-Process -FilePath '%~f0' -Verb RunAs"
    exit /b
)

powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0selfcheck.ps1"
set "RC=%errorlevel%"

echo.
if "%RC%"=="0" (
    echo [OK] ALL CHECKS PASSED
) else (
    echo [FAIL] SOME CHECKS FAILED  ^(exit %RC%^)
)
echo.
pause
