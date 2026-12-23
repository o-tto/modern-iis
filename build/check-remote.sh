#!/usr/bin/env bash
# Installs Modern IIS over SSH on a clean Debian without a desktop, and manages it from here, as the manager does. Needs Docker.
#   bash build/check-remote.sh <the packed program for this processor>
set -euo pipefail
package=$(realpath "$1"); chmod +x "$package"
cd "$(dirname "$0")/.."
docker build -q -t modern-iis-check - <<'D'
FROM debian:13
RUN apt-get update && DEBIAN_FRONTEND=noninteractive apt-get install --yes --no-install-recommends systemd systemd-sysv dbus openssh-server \
 && echo 'root:right-password' | chpasswd && useradd -m -s /bin/bash visitor && echo 'visitor:right-password' | chpasswd \
 && echo 'PermitRootLogin yes' > /etc/ssh/sshd_config.d/check.conf
CMD ["/sbin/init"]
D
docker run -d --name modern-iis-check --privileged --tmpfs /run --tmpfs /tmp -p 127.0.0.1:2222:22 -p 127.0.0.1:8090:8090 modern-iis-check >/dev/null
trap 'docker exec modern-iis-check journalctl -u modern-iis --no-pager -n 40 || true; docker rm -f modern-iis-check >/dev/null' EXIT
for _ in $(seq 1 60); do docker exec modern-iis-check systemctl is-active -q ssh && break; sleep 0.5; done
MODERNIIS_CHECK_PACKAGE=$package dotnet test tests/ModernIIS.Tests -c Release --filter "FullyQualifiedName~RemoteTests" --logger "console;verbosity=normal"
# Also there it can be removed, without a desktop.
docker exec modern-iis-check /opt/modern-iis/ModernIIS --uninstall --yes
if docker exec modern-iis-check test -e /opt/modern-iis/version.txt; then echo "It is still there after removing it."; exit 1; fi
