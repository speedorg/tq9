#!/bin/bash
# Makes a fresh Linux machine ready for tools/check.sh: the .NET SDK of global.json, a running Docker, the image of the database, a user for the tests. May be run again. Needs root.
set -eu; cd "$(dirname "$0")/.."
want=$(sed -nE 's/.*"version": *"([0-9.]+)".*/\1/p' global.json); to=${DOTNET_ROOT:-/opt/dotnet}; new=$(mktemp -d); trap 'rm -rf "$new"' EXIT

if ! docker info > /dev/null 2>&1; then
  nohup dockerd > /var/log/dockerd.log 2>&1 &
  for _ in $(seq 60); do docker info > /dev/null 2>&1 && break; sleep 1; done
  docker info > /dev/null 2>&1 || { echo "Docker does not start:"; tail -5 /var/log/dockerd.log; exit 1; }
fi

has() { "$to/dotnet" --list-sdks 2> /dev/null | grep -q "^$want "; }
by_script() {
  curl -fsSI -m 20 "https://builds.dotnet.microsoft.com/dotnet/Sdk/$want/dotnet-sdk-$want-linux-x64.tar.gz" > /dev/null || return 1      # else the script tries for a minute
  curl -fsSL -m 60 https://dot.net/v1/dotnet-install.sh -o "$new/install.sh" || curl -fsSL -m 60 https://raw.githubusercontent.com/dotnet/install-scripts/main/src/dotnet-install.sh -o "$new/install.sh" || return 1
  bash "$new/install.sh" --version "$want" --install-dir "$to" --no-path
}
by_image() {      # where the network does not let the script load anything: the same SDK out of its official image
  local box; box=$(docker create "mcr.microsoft.com/dotnet/sdk:$want") || return 1
  mkdir -p "$to" && docker cp -q "$box:/usr/share/dotnet/." "$to/"; local ok=$?; docker rm "$box" > /dev/null; return $ok
}
has || { by_script && has; } || { echo "the install script cannot load the SDK here, taking the image"; by_image && has; } || { echo "no SDK $want"; exit 1; }
[ "$(command -v dotnet || true)" ] || ln -s "$to/dotnet" /usr/local/bin/dotnet

for _ in 1 2 3; do docker pull -q postgres:18-alpine && break; sleep 5; done; docker image inspect postgres:18-alpine > /dev/null
# root writes into a file that is read-only, and the tests of a journal that is away need one that cannot be written
id tester > /dev/null 2>&1 || useradd -m tester; usermod -aG docker tester
for tool in node npm java python3; do command -v "$tool" > /dev/null || echo "missing: $tool (tools/check.sh needs it)"; done
echo "ready: SDK $(dotnet --version), Docker $(docker version -f '{{.Server.Version}}'). Run the tests as an ordinary user: chown -R tester . && runuser -u tester -- bash tools/check.sh"
