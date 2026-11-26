@echo off
setlocal
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0uninstall.ps1" %*
set "TFWR_EXIT=%ERRORLEVEL%"
echo.
pause
exit /b %TFWR_EXIT%
