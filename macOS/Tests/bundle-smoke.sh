#!/bin/sh
# Check a local development bundle without launching a GUI or opening a network port.
set -eu
root=$(CDPATH= cd -P "$(dirname "$0")/../.." && pwd)
bundle=${1:-"$root/dist/ValleyManager.app"}
if [ ! -d "$bundle" ]; then
    echo "Missing bundle: $bundle" >&2
    exit 1
fi
bundle=$(CDPATH= cd -P "$bundle" && pwd)
info="$bundle/Contents/Info.plist"
resources="$bundle/Contents/Resources"
server="$resources/Server/ValleyServer.Lan"
plutil -lint "$info"
test "$(plutil -extract CFBundleIdentifier raw "$info")" = io.github.zh1zhi.valleyserver.manager
test "$(plutil -extract CFBundleExecutable raw "$info")" = ValleyManager
test -s "$resources/$(plutil -extract CFBundleIconFile raw "$info")"
for executable in "$bundle/Contents/MacOS/ValleyManager" "$server"; do
    test -x "$executable"
    lipo "$executable" -verify_arch arm64
done
codesign --verify --strict --deep "$bundle"
test -s "$resources/LICENSE"
for name in dotnet dotnet-third-party K4os.Compression.LZ4 SpaceWizards.Lidgren.Network; do
    test -s "$resources/licenses/$name.txt"
done
if find "$bundle" \( -type l -o -name '.lan.lock' -o -name 'current.json' -o -name 'snapshot-*.json' \
    -o -name 'config.json' -o -name 'lan-data' -o -name 'scene-test-data' -o -name 'saves' \
    -o -iname '*.xnb' -o -iname '*Stardew*' -o -iname 'Content' \) | grep -q .; then
    echo 'Unexpected link, saved state or game asset in bundle.' >&2
    exit 1
fi
# A valid ZIP checksum and a successful --help on a developer machine cannot
# detect Homebrew libraries. Check the exact payload before it is executed.
if ! sh "$root/scripts/lan/check-native.sh" "$resources/Server"; then
    echo 'Embedded LAN host is not portable. Rebuild without --reuse-lan.' >&2
    exit 1
fi
trial=$(mktemp -d "${TMPDIR:-/tmp}/valley-smoke.XXXXXX")
trap 'rm -rf "$trial"' EXIT
# Run the same embedded apphost that the manager launches, with no SDK in PATH.
usage=$(cd "$trial" && env -i PATH=/usr/bin:/bin HOME="$trial" DOTNET_ROOT="$trial/no-dotnet" "$server" --help)
case "$usage" in
    *"--new-players 1..8"*--status-json*--manager-input*--farm-report*"--expand-players 4|8"*) ;;
    *) echo 'Server lacks eight-player, expansion or manager support. Rebuild without --reuse-lan.' >&2; exit 1 ;;
esac
test ! -e "$trial/lan-data"
echo "PASS arm64 app, signature, licenses, isolated LAN host"
