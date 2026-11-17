#!/usr/bin/env sh
set -eu

script_dir=$(CDPATH= cd -- "$(dirname -- "$0")" && pwd)
repository_root=$(CDPATH= cd -- "$script_dir/../.." && pwd)
cd "$repository_root"

platform_only=false
case "${1:-}" in
  --platform-only) platform_only=true ;;
  "") [ -f package.json ] || platform_only=true ;;
  *) echo "Usage: $0 [--platform-only]" >&2; exit 2 ;;
esac

if [ "$platform_only" = false ]; then
echo "[1/10] IDC prototype tests"
npm test
npm run test:deploy

echo "[2/10] IDC prototype build"
npm run build
fi

echo "[3/10] IoT backend restore and build"
"$script_dir/dotnet.sh" restore platform/backend/IoTPlatform.sln --locked-mode --verbosity minimal
"$script_dir/dotnet.sh" build platform/backend/IoTPlatform.sln --no-restore --configuration Release --verbosity minimal

echo "[4/10] IoT backend formatting"
"$script_dir/dotnet.sh" format platform/backend/IoTPlatform.sln --verify-no-changes --no-restore --verbosity quiet

echo "[5/10] IoT backend unit and architecture tests"
"$script_dir/dotnet.sh" test platform/backend/IoTPlatform.sln --no-build --configuration Release --verbosity minimal --filter Category!=PostgreSql

echo "[6/10] PostgreSQL migration and adapter contracts"
"$script_dir/test-postgres.sh"

echo "[7/10] Backend dependency vulnerability audit"
audit_output=$("$script_dir/dotnet.sh" list platform/backend/IoTPlatform.sln package --include-transitive --vulnerable)
printf '%s\n' "$audit_output"
case "$audit_output" in
  *"has the following vulnerable packages"*)
    echo "Backend dependency vulnerability audit failed." >&2
    exit 1
    ;;
esac

echo "[8/10] IoT frontend checks"
pnpm --dir platform/frontend install --frozen-lockfile
pnpm --dir platform/frontend check

echo "[9/10] Performance model"
node platform/tests/performance/validate-profile.mjs

echo "[10/10] Documentation links and repository hygiene"
node platform/scripts/check-docs.mjs
python3 -m unittest discover -s platform/tests/tooling -p 'test_*.py'
python3 platform/scripts/audit-licenses.py --check
python3 platform/scripts/opensource.py audit
if [ "$(git rev-parse --show-toplevel 2>/dev/null || true)" = "$repository_root" ]; then
  git diff --check
fi

echo "All framework checks passed."
