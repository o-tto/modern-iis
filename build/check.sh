#!/usr/bin/env bash
# Installs the packed program as a person would, crashes it, updates it, removes it, and checks that the settings survive all of it. Run it as administrator or root.
# For CI and throwaway machines only: it replaces the sites of the current user.
set -euo pipefail
[ -n "${CI:-}" ] || { echo "This changes the machine. It is meant for CI."; exit 1; }
cd "$(dirname "$0")/.."
if [ "${OS:-}" = Windows_NT ]; then
  program=release/win-x64/ModernIIS.exe
  user=$(powershell -NoProfile -Command "[Security.Principal.WindowsIdentity]::GetCurrent().User.Value" | tr -d '\r')
  data=$(cygpath -m "$LOCALAPPDATA")/ModernIIS; www=$(cygpath -m "$USERPROFILE")/modern-iis-check; installed=$(cygpath -m "$ProgramData")/ModernIIS
  crash() { taskkill //F //IM ModernIIS.Karen.exe >/dev/null; }
else
  program=release/linux-x64/ModernIIS; chmod +x "$program"
  user=${SUDO_UID:-$(id -u)}
  data=$HOME/.local/share/modern-iis; www=$HOME/modern-iis-check; installed=/var/lib/modern-iis
  crash() { systemctl kill --signal=KILL --kill-whom=main modern-iis; }
fi
site() {
  for _ in $(seq 1 60); do curl -fs --max-time 3 http://127.0.0.1:8024/ 2>/dev/null | grep -q 'It works' && { echo "ok: $1"; return; }; sleep 0.5; done
  echo "The site does not answer: $1"; cat "$installed"/logs/*.log || true; exit 1
}
mkdir -p "$data" "$www"
echo 'It works' > "$www/index.html"
# Closed to everybody else, as in a real home folder.
if [ "${OS:-}" = Windows_NT ]; then icacls "$(cygpath -w "$www")" //inheritance:r //grant "$USERNAME:(OI)(CI)F" "SYSTEM:(OI)(CI)F" >/dev/null; else chmod 700 "$www"; fi
cat > "$data/modern-iis.json" <<JSON
{ "sites": [{ "id": 1, "name": "check", "physicalPath": "$www", "applicationPool": "check", "type": "static", "bindings": [{ "port": 8024 }] }], "applicationPools": [{ "name": "check" }] }
JSON

setup() { "$program" --setup install "$user" "$data" --yes; }
refuses() { if setup; then echo "This should have been refused: $1"; exit 1; fi; site "refused, and the site kept running: $1"; }
settings=$installed/modern-iis.json

setup; site "installed, with the site of the user"
crash; sleep 1; site "back after a crash"

cp "$settings" before.json
setup; site "updated"
cmp "$settings" before.json; echo "ok: the update changed no settings"

# Never an older version over a newer one, and never a version that cannot read the settings.
if [ "${OS:-}" = Windows_NT ]; then version=$(cygpath -m "$PROGRAMFILES")/"Modern IIS/version.txt"; else version=/opt/modern-iis/version.txt; fi
cp "$version" version.txt; printf '99.0.0\nother' > "$version"; refuses "an older version"; cat version.txt > "$version"
sed 's/"sites"/"fromTheFuture": 1, "sites"/' before.json > "$settings"; refuses "settings that this version does not know"
grep -q fromTheFuture "$settings" || { echo "The settings were changed."; exit 1; }
cat before.json > "$settings"

# A version that does not start: the old one comes back with the same settings.
MODERNIIS_CHECK_BROKEN=1 refuses "a version that does not start"
cmp "$settings" before.json; echo "ok: putting the old version back changed no settings"

"$program" --setup remove
if curl -fs --max-time 3 http://127.0.0.1:8024/ >/dev/null; then echo "The server still runs."; exit 1; fi
cmp "$settings" before.json; echo "ok: removed, settings kept"
setup; site "installed again, with the same settings"
cmp "$settings" before.json
"$program" --setup remove
