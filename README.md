# Odosielanie štúdií (ePACS / mDEX / T3C)

Samostatná webová služba na odosielanie DICOM štúdií. Beží na Windows Server, vlastný webový server (Kestrel), predvolený port 8449.
© 2026 VIAIMAGIA.COM & Claude

## Stav
- `StudySender.Core` – zoznam účastníkov (getae.xml, CSV, ručne), SQLite úložisko, synchronizácia s poistkou 80 %, vyhľadávanie, určenie adresy príjemcu.
- `StudySender.Host` – webová služba (Windows služba, HTTPS z PFX, `/api/health`). Admin rozhranie a odosielanie DICOM sú ďalšie etapy.
- `installer` – inštalátor Inno Setup (port, názov servera, SSL certifikát, priečinok dát, firewall).

## Zostavenie inštalátora (Windows)
Spustite `build\Build-Installer.cmd`. Skript skontroluje prostredie, chýbajúci .NET SDK 10 a Inno Setup 6 stiahne a nainštaluje, spustí testy, vytvorí publish a skompiluje inštalátor do `build\installer`.

## Dôležité
- Do repozitára nepatria reálne údaje pacientov ani reálne názvy zariadení; testy používajú vymyslené dáta.
- DICOM sa nikdy nemení, do logov a denníka sa nezapisujú mená pacientov.
