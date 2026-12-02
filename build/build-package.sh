#!/usr/bin/env bash
# Zostaví ZIP balík na priame nasadenie (bez Inno Setup): self-contained win-x64 + skripty.
set -euo pipefail
cd "$(dirname "$0")/.."
VER=$(grep -oP '(?<=<Version>)[^<]+' src/StudySender.Host/StudySender.Host.csproj)
OUT=build/package; rm -rf "$OUT"; mkdir -p "$OUT/app" "$OUT/scripts"
dotnet publish src/StudySender.Host/StudySender.Host.csproj -c Release -r win-x64 --self-contained true -o "$OUT/app" --nologo
cp installer/package/*.cmd "$OUT/"; cp installer/scripts/*.ps1 "$OUT/scripts/"
cat > "$OUT/PRECITAJ.txt" <<T
Via.Imagia Teleradiology Gateway - verzia $VER
1. Rozbalte cely ZIP (napr. na C:\\Temp\\StudySender).
2. Pravy klik na Install.cmd - Spustit ako spravca. Skript skontroluje prostredie, opyta sa na port, nazov servera a prveho spravcu.
   Tiche nasadenie: Install.cmd -Port 8449 -Hostname server.example -CertMode selfsigned
3. Otvorte adresu, ktoru skript vypise. Bez prveho spravcu zadajte kod zo suboru setup-code.txt (C:\\ProgramData\\StudySender).
Pri chybe poslite %TEMP%\\StudySender-install.log a logs\\app.log z priecinka udajov.
Odinstalovanie: Uninstall.cmd (ako spravca).
T
(cd "$OUT" && rm -f "../StudySender-$VER-win-x64.zip" && zip -qr "../StudySender-$VER-win-x64.zip" .)
echo "build/StudySender-$VER-win-x64.zip"
