#!/usr/bin/env sh
set -eu

export DOTNET_CLI_UI_LANGUAGE=en

script_dir=$(CDPATH= cd -- "$(dirname -- "$0")" && pwd)
repository_root=$(CDPATH= cd -- "$script_dir/../.." && pwd)

if command -v dotnet >/dev/null 2>&1; then
  dotnet_major=$(dotnet --version | cut -d. -f1)
  if [ "$dotnet_major" = "10" ]; then
    exec dotnet "$@"
  fi
fi

if ! command -v docker >/dev/null 2>&1; then
  echo "需要 .NET 10 SDK，或安装并启动 Docker。" >&2
  exit 1
fi

sdk_image=${IOT_DOTNET_SDK_IMAGE:-mcr.microsoft.com/dotnet/sdk:10.0}
mirror_image=mcr.m.daocloud.io/dotnet/sdk:10.0

# Prefer the requested official image. An already cached mirror can be used
# offline; never silently download a third-party mirror on a clean machine.
if [ -z "${IOT_DOTNET_SDK_IMAGE:-}" ] \
  && ! docker image inspect "$sdk_image" >/dev/null 2>&1 \
  && docker image inspect "$mirror_image" >/dev/null 2>&1; then
  sdk_image=$mirror_image
fi

exec docker run --rm \
  -e DOTNET_CLI_HOME=/tmp/dotnet \
  -e DOTNET_CLI_UI_LANGUAGE \
  -e NUGET_PACKAGES=/nuget \
  -e IOT_DOTNET_PROXY_URL \
  -e IOT_DOTNET_NO_PROXY \
  -e IOT_TEST_POSTGRES_CONNECTION_STRING \
  --add-host host.docker.internal:host-gateway \
  -v iot-platform-nuget:/nuget \
  -v "$repository_root:/workspace" \
  -w /workspace \
  "$sdk_image" \
  sh -ec 'if [ -n "${IOT_DOTNET_PROXY_URL:-}" ]; then
    export HTTP_PROXY="$IOT_DOTNET_PROXY_URL" HTTPS_PROXY="$IOT_DOTNET_PROXY_URL"
    export NO_PROXY="${IOT_DOTNET_NO_PROXY:-localhost,127.0.0.1,host.docker.internal}"
  fi
  exec dotnet "$@"' dotnet "$@"
