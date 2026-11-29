#!/usr/bin/env bash
# Kontrola, či sa do verejného repozitára nedostali reálne identifikátory (pacienti, organizácie, adresy).
# Použitie:  build/check-identifiers.sh            - skontroluje súbory pripravené na commit (pre-commit)
#            build/check-identifiers.sh --all      - skontroluje všetky sledované súbory (CI)
# Zoznam zakázaných výrazov (regulárne výrazy, jeden na riadok) môže byť:
#   - v súbore .identifiers.local (je v .gitignore, zostáva len na vašom počítači)
#   - v premennej prostredia IDENTIFIER_DENYLIST (v CI ako GitHub secret)
# Riadok s textom "identifiers:ok" sa preskočí. © 2026 VIAIMAGIA.COM & Claude
set -u
cd "$(git rev-parse --show-toplevel)"
if [ "${1:-}" = "--all" ]; then files=$(git ls-files); else files=$(git diff --cached --name-only --diff-filter=ACM); fi
[ -z "$files" ] && exit 0

tmp=$(mktemp -d); trap 'rm -rf "$tmp"' EXIT
deny="$tmp/deny"; found="$tmp/found"; : > "$deny"; : > "$found"
[ -f .identifiers.local ] && grep -vE '^\s*(#|$)' .identifiers.local >> "$deny"
[ -n "${IDENTIFIER_DENYLIST:-}" ] && printf '%s\n' "$IDENTIFIER_DENYLIST" | grep -vE '^\s*(#|$)' >> "$deny"

# vypíše "súbor:riadok: popis" pre každý riadok zo vstupu vo formáte "riadok:text"
emit() { local f=$1 msg=$2; while IFS=: read -r n _; do echo "  $f:$n: $msg" >> "$found"; done; }

while IFS= read -r f; do
  [ -f "$f" ] || continue
  case "$f" in build/check-identifiers.sh|*.png|*.bmp|*.ico|*.dll|*.exe|*.pfx|*.db) continue ;; esac
  case "$f" in getae*.xml|*/getae*.xml) echo "  $f: súbor getae*.xml s reálnym zoznamom sa nesmie ukladať do repozitára" >> "$found"; continue ;; esac
  grep -Iq . "$f" || continue

  grep -nE '\b[0-9]{6}/[0-9]{3,4}\b' "$f" | grep -v 'identifiers:ok' | emit "$f" "vyzerá ako rodné číslo"
  grep -nE '(^|[^0-9.])([0-9]{1,3}\.){3}[0-9]{1,3}([^0-9.]|$)' "$f" | grep -v 'identifiers:ok' \
    | grep -vE '1\.3\.6\.1|127\.[0-9]+\.[0-9]+\.[0-9]+|0\.0\.0\.0|192\.0\.2\.|198\.51\.100\.|203\.0\.113\.|(^|[^0-9.])10\.1\.1\.1([^0-9.]|$)' \
    | emit "$f" "IP adresa mimo dokumentačných rozsahov (použite 192.0.2.x alebo pridajte identifiers:ok)"
  grep -nE '[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}' "$f" | grep -v 'identifiers:ok' \
    | grep -vE '@[A-Za-z0-9.-]*example|noreply@anthropic\.com|@types/' | emit "$f" "e-mailová adresa mimo domény example"
  if [ -s "$deny" ]; then
    grep -niEf "$deny" "$f" | grep -v 'identifiers:ok' | emit "$f" "obsahuje zakázaný výraz zo zoznamu"
  fi
done <<< "$files"

if [ -s "$found" ]; then
  echo "Kontrola identifikátorov NEPREŠLA – v repozitári nesmú byť reálne mená, rodné čísla, adresy ani e-maily:"
  cat "$found"
  echo "Opravte riadky (použite vymyslené hodnoty) alebo ich vedome označte textom identifiers:ok."
  exit 1
fi
echo "Kontrola identifikátorov: v poriadku."
