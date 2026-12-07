#!/usr/bin/env bash
set -euo pipefail

cd -- "$(dirname -- "${BASH_SOURCE[0]}")"

profile="${XDG_DATA_HOME:-$HOME/.local/share}/com.kesomannen.gale/lethal-company/profiles/SchizoLC Dev"
if [[ ! -d "$profile" ]]; then
    printf 'Gale profile not found at %s\n' "$profile" >&2
    exit 1
fi

./build.sh

destination="$profile/BepInEx/plugins/SchizoLC/SchizoLC.dll"
install -Dm644 -- src/bin/Release/netstandard2.1/SchizoLC.dll "$destination"
printf 'Installed %s\n' "$destination"
