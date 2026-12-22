#!/usr/bin/env bash
# Builds Modern IIS and opens the manager. The manager starts the server in the background, where it stays
# until you choose Stop. Run this again after an update; "./run.sh build" does the same without opening anything.
set -euo pipefail
cd "$(dirname "$0")"
dotnet build src/Karen -c Release -v quiet --nologo
dotnet build src/Rath -c Release -v quiet --nologo
# The sites are only away while the files are replaced, not during the build.
if [ -x app/server/ModernIIS.Karen ]; then app/server/ModernIIS.Karen --stop; fi
dotnet publish src/Karen -c Release --no-build -v quiet --nologo -o app/server
dotnet publish src/Rath -c Release --no-build -v quiet --nologo -o app/manager
[ "${1:-}" = build ] || exec app/manager/ModernIIS.Rath
