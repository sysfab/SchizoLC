#!/usr/bin/env bash
set -euo pipefail

cd -- "$(dirname -- "${BASH_SOURCE[0]}")"

exec nix develop --command dotnet build src/SchizoLC.csproj --configuration Release
