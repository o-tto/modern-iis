#!/usr/bin/env bash
# Installs the packed program as a person would, crashes it, updates it, removes it, and checks that the settings survive all of it. Run it as administrator or root.
# For CI and throwaway machines only: it replaces the sites of the current user.
set -euo pipefail
trap '[ $? = 0 ] || { echo "--- The log of the server:"; tail -n 60 "${installed:-none}"/logs/*.log; } || true' EXIT
[ -n "${CI:-}" ] || { echo "This changes the machine. It is meant for CI."; exit 1; }
cd "$(dirname "$0")/.."
if [ "${OS:-}" = Windows_NT ]; then
  program=release/win-x64/ModernIIS.exe
  user=$(powershell -NoProfile -Command "[Security.Principal.WindowsIdentity]::GetCurrent().User.Value" | tr -d '\r')
  data=$(cygpath -m "$LOCALAPPDATA")/ModernIIS; www=$(cygpath -m "$USERPROFILE")/modern-iis-check; installed=$(cygpath -m "$ProgramData")/ModernIIS
  crash() { taskkill //F //IM ModernIIS.Karen.exe >/dev/null; }
else
  if [ "$(uname -m)" = aarch64 ]; then program=release/linux-arm64/ModernIIS-arm64; else program=release/linux-x64/ModernIIS; fi
  chmod +x "$program"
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
# Two real apps, to see what they may do.
apps=$www-apps
for app in shop blog; do mkdir -p "$apps/$app"; cp -r tests/SampleApp/bin/Release/net10.0/. "$apps/$app"; echo secret > "$apps/$app/secret.txt"; done
# Closed to everybody else, as in a real home folder.
for folder in "$www" "$apps"; do
  if [ "${OS:-}" = Windows_NT ]; then icacls "$(cygpath -w "$folder")" //inheritance:r //grant "$USERNAME:(OI)(CI)F" "SYSTEM:(OI)(CI)F" >/dev/null; else chmod 700 "$folder"; fi
done
# And one that is built from its source, in a place where the account for builds can read it.
if [ "${OS:-}" = Windows_NT ]; then repository=C:/modern-iis-check.git; else repository=/srv/modern-iis-check.git; fi
# Copied, because linked files would keep the closed permissions of the temporary folder.
source=$(mktemp -d); cp tests/SampleApp/*.cs tests/SampleApp/*.csproj Directory.Build.props "$source"
git -C "$source" init -q; git -C "$source" add .; git -C "$source" -c user.name=check -c user.email=check@example.com commit -qm check; git clone -q --bare --no-hardlinks "$source" "$repository"
cat > "$data/modern-iis.json" <<JSON
{ "sites": [
    { "id": 1, "name": "check", "physicalPath": "$www", "applicationPool": "check", "type": "static", "bindings": [{ "port": 8024 }] },
    { "id": 2, "name": "shop", "physicalPath": "$apps/shop", "applicationPool": "shop", "bindings": [{ "port": 8025 }] },
    { "id": 3, "name": "blog", "physicalPath": "$apps/blog", "applicationPool": "blog", "bindings": [{ "port": 8026 }] },
    { "id": 4, "name": "built", "physicalPath": "$installed/sites/built/www", "applicationPool": "built", "bindings": [{ "port": 8027 }], "homeOnly": true, "deployment": { "repository": "$repository", "folder": "built" } } ],
  "applicationPools": [{ "name": "check" }, { "name": "shop" }, { "name": "blog" }, { "name": "built" }] }
JSON

setup() { SECONDS=0; "$program" --setup install "$user" "$data" --yes && echo "(took $SECONDS seconds)"; }
refuses() { if setup; then echo "This should have been refused: $1"; exit 1; fi; site "refused, and the site kept running: $1"; }
settings=$installed/modern-iis.json

setup; site "installed, with the site of the user"

ask() { curl -s --max-time 60 -G "http://127.0.0.1:$1/$2" "${@:4}" | grep -q "^$3" || { echo "Not as it should be: $*"; curl -s -G "http://127.0.0.1:$1/$2" "${@:4}"; cat "$installed"/logs/*.log; exit 1; }; echo "ok: site $1, $2 ${*:4} -> $3"; }
path() { echo --data-urlencode "path=$1"; }
echo "The sites run as $(curl -s http://127.0.0.1:8025/user) and $(curl -s http://127.0.0.1:8026/user)."
[ "$(curl -s http://127.0.0.1:8025/user)" != "$(curl -s http://127.0.0.1:8026/user)" ]
ask 8025 works yes
ask 8025 write yes $(path "$apps/shop/data.txt")
ask 8025 read yes $(path "$apps/shop/secret.txt")
ask 8025 read no $(path "$apps/blog/secret.txt")
ask 8025 write no $(path "$apps/blog/data.txt")
ask 8025 read no $(path "$installed/certificates")
ask 8025 read no $(path "$installed/logs")
ask 8025 write no $(path "$installed/modern-iis.json")
if [ "${OS:-}" = Windows_NT ]; then
  ask 8025 read no $(path "$installed/modern-iis.json")
  pipe=ModernIIS.Karen.$(cygpath -w "$installed" | tr -d '\n' | tr a-z A-Z | sha256sum | cut -c1-16 | tr a-z A-Z) # see Locations.At
  ask 8025 pipe no --data-urlencode "name=$pipe"
  powershell -NoProfile -Command "Get-CimInstance Win32_Process -Filter \"Name like 'ModernIIS%' or Name='dotnet.exe'\" | ForEach-Object { \$o = Invoke-CimMethod \$_ -MethodName GetOwner; \$_.Name + ' runs as ' + \$o.Domain + '\\' + \$o.User }" | tee owners.txt
  grep -q 'Runkle.exe runs as Modern IIS' owners.txt; grep -q 'ModernIIS.shop.exe runs as Modern IIS.shop' owners.txt; grep -q 'ModernIIS.check.exe runs as Modern IIS.check' owners.txt
else
  ps -eo user:32,comm,args | grep ModernIIS | grep -v grep | tee owners.txt
  grep -q '^modern-iis-shop.* ModernIIS.shop ' owners.txt; grep -q '^modern-iis-check.* ModernIIS.check ' owners.txt
fi

version=$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' Directory.Build.props)
# Asks the server something, as the manager does: method, address without the first slash, and JSON.
karen() {
  if [ "${OS:-}" = Windows_NT ]; then
    METHOD=$1 ADDRESS=$2 BODY=${3:-} VERSION=$version PIPE=$pipe powershell -NoProfile -Command '$p = New-Object IO.Pipes.NamedPipeClientStream ".", $env:PIPE; $p.Connect(5000); $n = "`r`n"
      $body = [Text.Encoding]::UTF8.GetBytes("$env:BODY")
      $head = [Text.Encoding]::ASCII.GetBytes("$env:METHOD /$env:ADDRESS HTTP/1.1${n}Host: karen${n}ModernIIS-Version: $env:VERSION${n}Content-Type: application/json${n}Content-Length: $($body.Length)${n}Connection: close$n$n")
      $p.Write($head, 0, $head.Length); $p.Write($body, 0, $body.Length); (New-Object IO.StreamReader $p).ReadToEnd()'
  else curl -fsS -X "$1" -H "ModernIIS-Version: $version" -H "Content-Type: application/json" -d "${3:-}" --unix-socket /run/modern-iis/karen.sock "http://karen/$2"; echo; fi
}
look() { karen POST check "{ \"name\": \"look\", \"physicalPath\": \"\", \"binding\": { \"port\": 8029 }, \"startImmediately\": true, \"deployment\": { \"repository\": \"$1\" } }" > look.txt; cat look.txt; }
look "$repository"; grep -q '^\[\]' look.txt
look "$repository-gone"; grep -q 'fatal:' look.txt
[ -z "$(ls -A "$installed/deployments/.look")" ]; echo "ok: looked into a repository as the build user, and left nothing behind"

karen POST sites/4/firewall
if [ "${OS:-}" = Windows_NT ]; then netsh advfirewall firewall show rule "name=Modern IIS (home network)" | tee firewall.txt; else ufw show added | tee firewall.txt; grep -q 'from 192.168.0.0/16 to any port 8027 proto tcp' firewall.txt; fi
grep -q '192.168.0.0/16' firewall.txt; grep -qi 'fc00::/7' firewall.txt
echo "ok: the firewall lets the home network in"

karen POST sites/4/deploy
for _ in $(seq 1 180); do curl -fs --max-time 3 http://127.0.0.1:8027/user >/dev/null && break; grep -q "Error .*Ashby" "$installed"/logs/*.log && break; sleep 1; done
curl -fs --max-time 5 http://127.0.0.1:8027/user || { cat "$installed"/logs/*.log "$installed"/deployments/built/*.log; exit 1; }
echo; echo "ok: built from its source, and running"
ask 8027 read no $(path "$apps/shop/secret.txt")
ask 8025 read no $(path "$installed/sites/built/www")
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
if [ "${OS:-}" = Windows_NT ] && netsh advfirewall firewall show rule "name=Modern IIS (home network)"; then echo "The firewall is still open."; exit 1; fi
if curl -fs --max-time 3 http://127.0.0.1:8024/ >/dev/null; then echo "The server still runs."; exit 1; fi
cmp "$settings" before.json; echo "ok: removed, settings kept"
setup; site "installed again, with the same settings"
cmp "$settings" before.json
if [ "${OS:-}" = Windows_NT ]; then
  [ -f "$PROGRAMFILES/Modern IIS/uninstall.cmd" ]; "$PROGRAMFILES/Modern IIS/ModernIIS.exe" --uninstall --yes
else /opt/modern-iis/uninstall.sh --yes; fi
if curl -fs --max-time 3 http://127.0.0.1:8024/ >/dev/null; then echo "The server still runs."; exit 1; fi
cmp "$settings" before.json; echo "ok: the uninstaller works, settings kept"
