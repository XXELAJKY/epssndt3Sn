@echo off
rem Via.Imagia Teleradiology Gateway - instalacia z ZIP balika. Spustite ako spravca (pravy klik - Spustit ako spravca).
net session >nul 2>&1 || (echo Spustite tento subor ako spravca. & pause & exit /b 1)
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0scripts\Install-Package.ps1" %*
pause
