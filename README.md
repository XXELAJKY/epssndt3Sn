# Via.Imagia Teleradiology Gateway (ePACS / mDEX / T3C)

> Názov **Via.Imagia Teleradiology Gateway** sa vo všetkých jazykoch neprekladá. Technické názvy (služba, program, priečinok údajov) ostávajú `StudySender`, aby sa zachovala kompatibilita s aktualizáciami.

Samostatná webová služba na odosielanie DICOM štúdií zo zdrojových PACS do sietí ePACS.cz, mDEX a T3C.
Beží na Windows Server ako Windows služba s vlastným webovým serverom (Kestrel), predvolene HTTPS na porte 8449.
© 2026 VIAIMAGIA.COM & Claude

## Čo služba robí
- **Služby a inštancie:** ePACS, mDEX, T3C; každej možno vytvoriť viac inštancií (napr. ePACS služba 1–3). Všetky fungujú rovnako, líši sa len adresa a zoznam účastníkov.
- **Zdroje:** jeden alebo viac PACS. Používateľ má pridelené dvojice *PACS → služba* (napr. PACS1 → ePACS služba 1, PACS3 → mDEX 1) a vidí len ich.
- **Zoznam účastníkov:** z adresy `getae.xml`, zo súboru XML, z CSV alebo ručne. Poistka (nové < 80 % starého zoznamu sa neuloží), chýbajúci účastníci sa len deaktivujú.
- **Odosielanie:** vyhľadanie štúdií (C-FIND), stiahnutie do cache (C-GET, záloha C-MOVE), odoslanie (C-STORE po 200 objektov, Called AE = príjemca), zmazanie cache. Povinné potvrdenie príjemcu (aj na serveri).
- **Roly:** Recepcia, Laborant, Lekár (odosielajú), Marketing (celý denník, neodosiela), Admin (všetko).
- **Prihlásenie:** lokálne účty, voliteľne AD/LDAP (skupina → rola).
- **SSL:** nahratie PFX, vytvorenie CSR a import podpísaného certifikátu, self-signed; výmena certifikátu platí ihneď. Možno nahrať aj staršie interné certifikačné autority.
- **Notifikácie:** SMTP (STARTTLS, SSL/TLS, bez šifrovania), overenie certifikátu cez nahrané CA, skúšobný e-mail.
- **Denník:** bez mien pacientov; DICOM sa nikdy nemení.

## Štruktúra
- `src/StudySender.Core` – logika (zoznamy, DICOM, fronta, konfigurácia, certifikáty, LDAP, e-mail).
- `src/StudySender.Host` – webová služba, API a webové rozhranie (`wwwroot`, slovensky, štýl rodiny Via).
- `tests` – testy na vymyslených dátach (DICOM loopback: echo, find, get, store a celý prenos cez frontu).
- `installer` – Inno Setup skript a PowerShell skripty služby.
- `build` – `Build-Installer.cmd` (zostavenie inštalátora), `Run-Dev.cmd` (skúšobné spustenie).

## Spustenie na skúšku (Windows)
`build\Run-Dev.cmd` – skontroluje prostredie, doplní .NET SDK 10 a spustí službu na `http://localhost:8449`. Pri prvom otvorení stránky sa vytvorí účet správcu.

## Inštalátor (Windows)
`build\Build-Installer.cmd` skontroluje prostredie, doplní .NET SDK 10 a Inno Setup 6, spustí testy, vytvorí publish a skompiluje inštalátor do `build\installer`. Inštalátor sa pýta na port, názov servera, priečinok dát, SSL certifikát (PFX / self-signed / bez HTTPS) a pravidlo firewallu. Alternatíva bez Windows: workflow `Inštalátor (Windows)` v GitHub Actions.

### Grafický inštalátor
Sprievodca v slovenčine s vlastnou grafikou: úvodná stránka, informácie pred inštaláciou, výber priečinka, nastavenie servera (port, DNS názov, priečinok s údajmi), SSL certifikát, súhrn pred inštaláciou a na konci voľba „Otvoriť administráciu v prehliadači“. Kontroluje 64-bitový Windows a obsadenosť portu, pri aktualizácii zachová nastavenia a databázu, vytvorí odkazy v ponuke Štart, pri odinštalovaní sa spýta, či zmazať aj údaje.

Tiché nasadenie: `StudySender-Setup-0.1.0.exe /VERYSILENT /PORT=8449 /HOSTNAME=server.example /CERTMODE=selfsigned` (ďalej `/DATADIR=`, `/CERTMODE=pfx /PFXFILE= /PFXPASSWORD=`, `/CERTMODE=none`, `/ADMINUSER= /ADMINPASSWORD=` na vytvorenie prvého správcu; heslo na príkazovom riadku sa môže objaviť v histórii, pri ručnom nasadení radšej použite kód).

## Prvý správca, log, firewall, staršie SMTP (0.4.0)
- **Prvý správca.** Kým nie je žiadny správca, služba vytvorí jednorazový kód v súbore `setup-code.txt` v priečinku s údajmi (prístup len SYSTEM a správcovia servera). Bez kódu sa správca vytvoriť nedá. Inštalátor môže správcu vytvoriť aj sám (voliteľná stránka „Prvý správca“).
- **Log.** `<dáta>\logs\app.log`, rotácia 5 MB × 5, zobrazenie a stiahnutie v administrácii (Server a SSL). Bez údajov o pacientoch.
- **Firewall.** Ak je zapnutá voľba „Spravovať pravidlo firewallu“, pravidlo `StudySender` sa pri každom štarte a pri zmene portu v administrácii prepíše na aktuálny port (rovnako port SCP pre C-MOVE).
- **Staršie SMTP servery.** V Notifikáciách: režim TLS 1.0/1.1 (ak ho Windows dovoľuje), prijatie certifikátu bez názvu servera, nahratá interná CA. SSL certifikát webu je samostatná vec (Server a SSL).
- **Kontrola identifikátorov.** `build/Install-Hooks.cmd` nainštaluje pre-commit hook (`build/check-identifiers.sh`): blokuje rodné čísla, IP mimo dokumentačných rozsahov, e-maily mimo `example` a výrazy z vášho súboru `.identifiers.local` (mimo repozitára). V CI beží aj so secretom `IDENTIFIER_DENYLIST`.

- **O aplikácii.** Ikona „i“ vľavo dole. Odkaz na podporu vývoja sa v repozitári nenachádza; zobrazí sa len ak ho zadáte v `settings.json` (`"About": { "SupportUrl": "https://…" }`).

## Dôležité
- Do repozitára nepatria reálne údaje pacientov ani reálne názvy zariadení; všetky ukážky a testy sú vymyslené.
- Do logov a denníka sa nezapisujú mená pacientov.
- Známe upozornenia balíkov (NU1902/NU1903): MailKit a SQLitePCLRaw majú novšie verzie, ktoré vyžadujú úpravu kódu; treba ich sledovať.
