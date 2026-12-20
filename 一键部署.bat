@echo off
setlocal
cd /d "%~dp0"
chcp 936 >nul

title Seewo Camera Notice - One Click Deploy

rem ---- self elevate (fltmc works without the Server service) ----
fltmc >nul 2>&1
if not "%errorlevel%"=="0" (
    echo Requesting administrator privilege ...
    powershell -NoProfile -ExecutionPolicy Bypass -Command "Start-Process -FilePath '%~f0' -Verb RunAs"
    if errorlevel 1 (
        echo.
        echo [ERROR] Administrator privilege was not granted. Deploy aborted.
        pause
    )
    exit /b
)

echo ============================================================
echo   Seewo Camera Notice  one-click deploy
echo   Badge   : top-right 48x20 px solid rectangle (flush edge)
echo   Green   : camera in use
echo   Red     : camera + mic + seewo uploading
echo   Hidden  : otherwise (no black block)
echo   Logs    : .\Logs\yyyy-MM-dd.log
echo ============================================================
echo.

powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0install.ps1"
set "RC=%errorlevel%"

echo.
if not "%RC%"=="0" (
    echo ============================================================
    echo   [FAILED] Deploy failed, exit code %RC%
    echo   Re-run вт╪Л.bat and check the output above.
    echo ============================================================
) else (
    echo ============================================================
    echo   Deploy finished.
    echo   Config : C:\ProgramData\SeewoCameraNotice\config.ini
    echo   Log    : %~dp0Logs\yyyy-MM-dd.log
    echo   Preview: dist\preview\badge-green-48x20.png
    echo   Check  : run вт╪Л.bat
    echo   Remove : run uninstall.ps1
    echo ============================================================
)
echo.
pause
exit /b %RC%
