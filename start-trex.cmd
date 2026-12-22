@echo off
rem Starts T-Rex from Command Prompt or by double-click: runs start-trex.ps1 next to this file, passing on any arguments (for example -Check).
setlocal
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0start-trex.ps1" %*
set "TREX_CODE=%errorlevel%"
rem Keep the window open on a problem, so a double-clicked start shows what went wrong.
if not "%TREX_CODE%"=="0" pause
exit /b %TREX_CODE%
