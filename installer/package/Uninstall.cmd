@echo off
net session >nul 2>&1 || (echo Spustite tento subor ako spravca. & pause & exit /b 1)
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0scripts\Uninstall-Service.ps1"
rd /s /q "%ProgramFiles%\StudySender" 2>nul
echo Sluzba odstranena. Udaje v %ProgramData%\StudySender ostali (zmazte ich rucne, ak ich nepotrebujete).
pause
