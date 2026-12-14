@echo off
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0Install-Speech.ps1" %*
set "result=%ERRORLEVEL%"
pause
exit /b %result%
