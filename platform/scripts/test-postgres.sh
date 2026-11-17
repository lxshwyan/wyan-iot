#!/usr/bin/env sh
set -eu

script_dir=$(CDPATH= cd -- "$(dirname -- "$0")" && pwd)
repository_root=$(CDPATH= cd -- "$script_dir/../.." && pwd)
container_name="iot-platform-postgres-test-$$"
postgres_password="iot_test_only_password"
postgres_database="iot_platform_test"
postgres_image="postgres@sha256:538bdb8c6b278f2f09070a4d79f04a83363a795ed23ec0d92d6b70cabc398eae"

cleanup() {
  docker rm -f "$container_name" >/dev/null 2>&1 || true
}
trap cleanup EXIT INT TERM

docker run --detach \
  --name "$container_name" \
  --tmpfs /var/lib/postgresql/data:rw,noexec,nosuid,size=512m \
  -e POSTGRES_PASSWORD="$postgres_password" \
  -e POSTGRES_DB="$postgres_database" \
  -p 127.0.0.1::5432 \
  "$postgres_image" >/dev/null

attempt=0
until docker exec "$container_name" pg_isready -U postgres -d "$postgres_database" >/dev/null 2>&1; do
  attempt=$((attempt + 1))
  if [ "$attempt" -ge 30 ]; then
    docker logs "$container_name" >&2
    echo "PostgreSQL 测试容器未能按时就绪。" >&2
    exit 1
  fi
  sleep 1
done

host_port=$(docker port "$container_name" 5432/tcp | sed -n 's/.*:\([0-9][0-9]*\)$/\1/p' | head -n 1)
if [ -z "$host_port" ]; then
  echo "无法读取 PostgreSQL 测试端口。" >&2
  exit 1
fi

cd "$repository_root"
database_host="host.docker.internal"
if command -v dotnet >/dev/null 2>&1 && [ "$(dotnet --version | cut -d. -f1)" = "10" ]; then
  database_host="127.0.0.1"
fi

IOT_TEST_POSTGRES_CONNECTION_STRING="Host=$database_host;Port=$host_port;Database=$postgres_database;Username=postgres;Password=$postgres_password;Pooling=false;GSS Encryption Mode=Disable" \
  "$script_dir/dotnet.sh" test \
    platform/backend/tests/IoTPlatform.PostgreSql.Tests/IoTPlatform.PostgreSql.Tests.csproj \
    --configuration Release \
    --verbosity minimal \
    --filter Category=PostgreSql
