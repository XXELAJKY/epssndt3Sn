@echo off
rem Spustenie na skusobnom pocitaci bez instalacie.
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0Run-Dev.ps1" %*
