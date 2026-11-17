#!/usr/bin/env sh
set -eu

script_dir=$(CDPATH= cd -- "$(dirname -- "$0")" && pwd)
repository_root=$(CDPATH= cd -- "$script_dir/../.." && pwd)
cd "$repository_root"
"$script_dir/dotnet.sh" run \
  --project platform/backend/src/Hosts/IoTPlatform.Migration/IoTPlatform.Migration.csproj \
  --configuration Release \
  -- --check
