@echo off
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0register-file-association.ps1" %*
echo.
pause
