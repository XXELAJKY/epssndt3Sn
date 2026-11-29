@echo off
rem Nainštaluje git hook s kontrolou identifikátorov (vyžaduje Git for Windows). (c) 2026 VIAIMAGIA.COM & Claude
where bash >nul 2>nul || (echo Nenasiel sa bash. Nainstalujte Git for Windows. & exit /b 1)
bash "%~dp0install-hooks.sh"
