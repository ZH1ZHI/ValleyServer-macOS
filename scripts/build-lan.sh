#!/bin/sh
# Build only the independent LAN host. No game installation or client tooling is required.
set -eu
root=$(CDPATH= cd -P "$(dirname "$0")/.." && pwd)
cd "$root"
name=ValleyServer-Lan-osx-arm64
mkdir -p "$root/dist"
work=$(mktemp -d "$root/dist/.lan-publish.XXXXXX")
trap 'rm -rf "$work"' EXIT
stage="$work/$name"
mkdir -p "$stage/app" "$stage/licenses"
dotnet publish src/ValleyServer.Lan/ValleyServer.Lan.csproj -c Release -r osx-arm64 \
    --self-contained true -p:DebugType=none -p:DebugSymbols=false -o "$stage/app"
# The engine is a referenced project. Do not ship its separate console entry point.
rm -f "$stage/app/ValleyServer.Standalone" "$stage/app/ValleyServer.Standalone.deps.json" \
    "$stage/app/ValleyServer.Standalone.runtimeconfig.json"
cp scripts/lan/README.md LICENSE "$stage/"
cp scripts/lan/start.command "$stage/启动独立服.command"
chmod +x "$stage/启动独立服.command"
cp licenses/K4os.Compression.LZ4.txt licenses/SpaceWizards.Lidgren.Network.txt "$stage/licenses/"
runtime=$(plutil -extract runtimeOptions.includedFrameworks.0.version raw "$stage/app/ValleyServer.Lan.runtimeconfig.json")
packages=$(dotnet nuget locals global-packages --list)
runtime_dir="${packages#* }/microsoft.netcore.app.runtime.osx-arm64/$runtime"
cp "$runtime_dir/LICENSE.TXT" "$stage/licenses/dotnet.txt"
cp "$runtime_dir/THIRD-PARTY-NOTICES.TXT" "$stage/licenses/dotnet-third-party.txt"
if grep -Eiq 'Stardew|MonoGame|SMAPI|xTile' "$stage/app/ValleyServer.Lan.deps.json" ||
   find "$stage" \( -iname '*Stardew*' -o -iname '*MonoGame*' -o -iname '*.xnb' -o -iname 'Content' -o -type l \) | grep -q .; then
    echo "Unexpected dependencies in LAN package" >&2
    exit 1
fi
"$stage/启动独立服.command" --help
(cd "$work" && /usr/bin/zip -q -r "$name.zip" "$name")
mv "$work/$name.zip" "$root/dist/$name.zip"
(cd "$root/dist" && shasum -a 256 "$name.zip" > "$name.zip.sha256")
printf 'Built %s\n' "$root/dist/$name.zip"
