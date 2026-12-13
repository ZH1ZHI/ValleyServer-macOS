#!/bin/sh
# Local development only. Distribution requires separate signing and notarization.
set -eu
here=$(CDPATH= cd -P "$(dirname "$0")" && pwd)
root=$(dirname "$here")
cd "$root"
name=ValleyServer-Lan-osx-arm64
output="$root/dist/ValleyManager.app"
case "$#" in
    0) ./scripts/build-lan.sh ;;
    1) test "$1" = --reuse-lan || { echo "Usage: $0 [--reuse-lan]" >&2; exit 2; } ;;
    *) echo "Usage: $0 [--reuse-lan]" >&2; exit 2 ;;
esac
(cd dist && shasum -a 256 -c "$name.zip.sha256")
swift build --package-path "$here" -c release --arch arm64 --product ValleyManager
bin=$(swift build --package-path "$here" -c release --arch arm64 --show-bin-path)

work=$(mktemp -d "$root/dist/.manager.XXXXXX")
trap 'rm -rf "$work"' EXIT
bundle="$work/ValleyManager.app"
contents="$bundle/Contents"
resources="$contents/Resources"
mkdir -p "$contents/MacOS" "$resources" "$work/ValleyManager.iconset"
cp "$here/Info.plist" "$contents/"
cp "$bin/ValleyManager" "$contents/MacOS/"
swift "$here/Tools/BuildIcon.swift" "$work/ValleyManager.iconset"
iconutil -c icns "$work/ValleyManager.iconset" -o "$resources/ValleyManager.icns"

# Reuse the standalone release with its exact runtime and license notices.
ditto -x -k "dist/$name.zip" "$work/unpacked"
lan="$work/unpacked/$name"
mv "$lan/app" "$resources/Server"
mv "$lan/licenses" "$lan/LICENSE" "$resources/"
codesign --force --sign - --timestamp=none "$bundle"
"$here/Tests/bundle-smoke.sh" "$bundle"

# Keep an unrelated or modified bundle intact, even if it has the same name.
if [ -e "$output" ] || [ -L "$output" ]; then
    if [ -L "$output" ] || ! codesign --verify --deep --strict -R='identifier "io.github.zh1zhi.valleyserver.manager"' "$output"; then
        echo "Move the existing bundle aside before rebuilding: $output" >&2
        exit 1
    fi
    mv "$output" "$work/previous.app"
fi
if ! mv "$bundle" "$output"; then
    if [ -d "$work/previous.app" ]; then
        trap - EXIT
        mv "$work/previous.app" "$output"
    fi
    exit 1
fi
echo "Built $output (ad hoc, local development only)"
