#!/usr/bin/env bash
set -euo pipefail

cd -- "$(dirname -- "${BASH_SOURCE[0]}")"

./build.sh

destination="bundling/ShizoLC.zip"
staging_dir="$(mktemp -d bundling/.bundle.XXXXXX)"
trap 'rm -rf -- "$staging_dir"' EXIT

zip -jq "$staging_dir/ShizoLC.zip" \
    bundling/manifest.json \
    bundling/icon.png \
    bundling/README.md \
    src/bin/Release/netstandard2.1/SchizoLC.dll

mv -fT -- "$staging_dir/ShizoLC.zip" "$destination"
printf 'Created %s\n' "$destination"
