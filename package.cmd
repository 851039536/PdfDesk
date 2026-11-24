@echo off
rem One-click packaging wrapper: build + tests + publish + zip + smoke test.
rem Double-click to run, or call from a terminal:  package.cmd -SkipTests
setlocal
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0tools\package.ps1" %*
set "exitCode=%ERRORLEVEL%"
echo %cmdcmdline% | find /i "%~nx0" >nul && pause
exit /b %exitCode%
