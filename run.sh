#!/usr/bin/env bash
# Builds Modern IIS, starts the server and opens the manager. The server stops when the manager closes.
set -euo pipefail
cd "$(dirname "$0")"
dotnet build src/Karen -c Release -v quiet --nologo
dotnet build src/Rath -c Release -v quiet --nologo
src/Karen/bin/Release/net10.0/ModernIIS.Karen &
karen=$!
trap 'kill "$karen" 2>/dev/null; wait "$karen" 2>/dev/null' EXIT
src/Rath/bin/Release/net10.0/ModernIIS.Rath
