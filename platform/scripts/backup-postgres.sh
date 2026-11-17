#!/usr/bin/env sh
set -eu

: "${IOT_POSTGRES_CONNECTION_STRING:?请设置 IOT_POSTGRES_CONNECTION_STRING}"
: "${IOT_BACKUP_DIRECTORY:?请设置明确的 IOT_BACKUP_DIRECTORY}"

case "$IOT_BACKUP_DIRECTORY" in
  /|"$HOME"|"$HOME"/) echo "拒绝把备份目录设置为系统根目录或用户主目录。" >&2; exit 1 ;;
esac

mkdir -p "$IOT_BACKUP_DIRECTORY"
timestamp=$(date -u +%Y%m%dT%H%M%SZ)
backup_file="$IOT_BACKUP_DIRECTORY/iot-platform-$timestamp.dump"
pg_dump "$IOT_POSTGRES_CONNECTION_STRING" \
  --format=custom \
  --compress=9 \
  --no-owner \
  --no-privileges \
  --file="$backup_file"
pg_restore --list "$backup_file" >/dev/null
echo "$backup_file"
