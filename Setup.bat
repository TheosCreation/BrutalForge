@echo off
rem One-time BrutalForge setup: prerequisites, plugins, Rider integration, BrutalForge.slnx.
rem Options are passed through, for example: Setup.bat -Yes -SkipBuild
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0tools\Setup.ps1" %*
set SETUP_EXIT=%ERRORLEVEL%
echo.
if "%~1"=="" pause
exit /b %SETUP_EXIT%
