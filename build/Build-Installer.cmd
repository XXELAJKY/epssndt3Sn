@echo off
rem Spustenie zostavenia instalatora bez ohladu na ExecutionPolicy.
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0Build-Installer.ps1" %*
if errorlevel 1 (echo. & echo Zostavenie zlyhalo. & pause & exit /b 1)
pause
