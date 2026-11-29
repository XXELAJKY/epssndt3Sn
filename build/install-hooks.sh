#!/usr/bin/env bash
# Nainštaluje git hook, ktorý pred každým commitom spustí kontrolu identifikátorov. © 2026 VIAIMAGIA.COM & Claude
set -e
cd "$(git rev-parse --show-toplevel)"
printf '#!/usr/bin/env bash\nexec bash build/check-identifiers.sh\n' > .git/hooks/pre-commit
chmod +x .git/hooks/pre-commit build/check-identifiers.sh
echo "Hook pre-commit nainštalovaný. Vlastný zoznam zakázaných výrazov dajte do súboru .identifiers.local (nie je v repozitári)."
