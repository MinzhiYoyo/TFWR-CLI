@echo off
setlocal
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0install.ps1" %*
set "TFWR_EXIT=%ERRORLEVEL%"
if not "%TFWR_EXIT%"=="0" (
  echo.
  echo Installation failed. See %%LOCALAPPDATA%%\tfwr\logs\install.log
  pause
) else (
  if /I not "%~1"=="-NoPrompt" pause
)
exit /b %TFWR_EXIT%
