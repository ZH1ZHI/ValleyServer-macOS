#!/bin/sh
# Exercise a release build without relying on the maintainer's NuGet cache.
set -eu
root=$(CDPATH= cd -P "$(dirname "$0")/.." && pwd)
cd "$root"
trial=$(mktemp -d "${TMPDIR:-/tmp}/valley-lan-package.XXXXXX")
trap 'rm -rf "$trial"' EXIT
export NUGET_PACKAGES="$trial/packages"
./scripts/build-lan.sh
name=ValleyServer-Lan-osx-arm64
(cd dist && shasum -a 256 -c "$name.zip.sha256")
ditto -x -k "dist/$name.zip" "$trial/unpacked"
release="$trial/unpacked/$name"
test -s "$release/licenses/dotnet.txt"
test -s "$release/licenses/dotnet-third-party.txt"
env -i HOME="$trial" PATH=/usr/bin:/bin "$release/启动独立服.command" --help
env -i HOME="$trial" PATH=/usr/bin:/bin "$release/启动场景测试.command" --help
test ! -e "$release/scene-test-data"
test ! -e "$release/lan-data"
echo "PASS clean-cache build and extracted LAN launcher"
