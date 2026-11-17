#!/usr/bin/env sh
set -eu

: "${IOT_POSTGRES_CONNECTION_STRING:?请设置 IOT_POSTGRES_CONNECTION_STRING}"
: "${IOT_RESTORE_FILE:?请设置 IOT_RESTORE_FILE}"
: "${IOT_RESTORE_CONFIRM:?请把 IOT_RESTORE_CONFIRM 设置为备份文件名}"

if [ ! -f "$IOT_RESTORE_FILE" ]; then
  echo "备份文件不存在：$IOT_RESTORE_FILE" >&2
  exit 1
fi
if [ "$IOT_RESTORE_CONFIRM" != "$(basename "$IOT_RESTORE_FILE")" ]; then
  echo "恢复确认值必须与备份文件名完全一致。" >&2
  exit 1
fi

database_name=$(printf '%s' "$IOT_POSTGRES_CONNECTION_STRING" | sed -n 's/.*[Dd]atabase=\([^;]*\).*/\1/p')
case "$database_name" in
  ""|postgres|template0|template1) echo "拒绝恢复到未识别的数据库或 PostgreSQL 系统数据库。" >&2; exit 1 ;;
esac

pg_restore "$IOT_POSTGRES_CONNECTION_STRING" \
  --clean \
  --if-exists \
  --single-transaction \
  --no-owner \
  --no-privileges \
  "$IOT_RESTORE_FILE"
echo "恢复完成：$database_name"
