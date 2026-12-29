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
unpacked="$trial/独立服 测试"
ditto -x -k "dist/$name.zip" "$unpacked"
release="$unpacked/$name"
sh scripts/lan/check-native.sh "$release/app"
test -s "$release/licenses/dotnet.txt"
test -s "$release/licenses/dotnet-third-party.txt"
test -s "$release/snapshot-history.md"
grep -Fq '(snapshot-history.md)' "$release/README.md"
grep -Fq '(snapshot-history.md#english)' "$release/README.md"
grep -Fq -- '--restore-to' "$release/snapshot-history.md"
test -s "$release/task-board.md"
grep -Fq '(task-board.md)' "$release/README.md"
grep -Fq '!mail' "$release/task-board.md"
grep -Fq '!smith 4' "$release/README.md"
grep -Fq '!find' "$release/README.md"
test -s "$release/p1-gameplay.md"
test -s "$release/mine-combat.md"
grep -Fq '(mine-combat.md)' "$release/p1-gameplay.md"
grep -Fq '追击和救援' "$release/mine-combat.md"
grep -Fq 'Pursuit and rescue' "$release/mine-combat.md"
grep -Fq '!build well X Y' "$release/README.md"
grep -Fq '!build well 60 40' "$release/p1-gameplay.md"
grep -Fq '(p1-gameplay.md#en)' "$release/README.md"
grep -Fq '(p1-gameplay.md#zh)' "$release/README.md"
grep -Fq "!pickup X Y" "$release/p1-gameplay.md"
grep -Fq -- './start.sh --bind ' "$release/p1-gameplay.md"
grep -Fq '127.0.0.1' "$release/p1-gameplay.md"
# The ZIP must be readable offline. Check relative file links from each
# packaged Markdown guide even if the target exists in the source tree.
grep -hEo '\]\([^)]+\)' "$release"/*.md | sed -E 's/^..//;s/.$//;s/#.*$//' |
while IFS= read -r target; do
    case "$target" in
        ""|https://*|http://*|mailto:*) continue ;;
    esac
    if [ ! -f "$release/$target" ]; then
        echo "Missing packaged guide target: $target" >&2
        exit 1
    fi
done
env -i HOME="$trial" PATH=/usr/bin:/bin "$release/start.sh" --help
env -i HOME="$trial" PATH=/usr/bin:/bin "$release/启动独立服.command" --help
env -i HOME="$trial" PATH=/usr/bin:/bin "$release/启动场景测试.command" --help
# The scene launcher must pass maintenance requests through without
# adding world-creation flags. An absent farm returns 1, bad options 2.
check_scene_exit() {
    expected=$1
    shift
    result=0
    env -i HOME="$trial" PATH=/usr/bin:/bin "$release/启动场景测试.command" "$@" \
        >"$trial/scene-command.log" 2>&1 || result=$?
    if [ "$result" -ne "$expected" ]; then
        cat "$trial/scene-command.log" >&2
        echo "Scene launcher $1 returned $result, expected $expected" >&2
        exit 1
    fi
}
check_scene_exit 1 --farm-report
check_scene_exit 1 --snapshot-report
check_scene_exit 1 --restore-to "$trial/copy"
check_scene_exit 1 --expand-players 8
check_scene_exit 2 --new-scenes --snapshot-report
test ! -e "$trial/copy"
test ! -e "$release/scene-test-data"
test ! -e "$release/lan-data"
echo "PASS clean-cache build and extracted LAN launcher"

# Exercise the extracted host and its CLI with no SDK on PATH. Pointing the
# .NET fallback at a missing file also guards against a false positive on CI.
dotnet publish tests/ValleyServer.Lan.Tests -c Release -r osx-arm64 --self-contained true -o "$trial/harness"
env -i HOME="$trial" PATH=/usr/bin:/bin DOTNET_HOST_PATH="$trial/no-dotnet" \
    VALLEY_SERVER_EXECUTABLE="$release/app/ValleyServer.Lan" \
    "$trial/harness/ValleyServer.Lan.Tests" --persistence
env -i HOME="$trial" PATH=/usr/bin:/bin DOTNET_HOST_PATH="$trial/no-dotnet" \
    VALLEY_SERVER_EXECUTABLE="$release/app/ValleyServer.Lan" \
    "$trial/harness/ValleyServer.Lan.Tests" --history-restarts
