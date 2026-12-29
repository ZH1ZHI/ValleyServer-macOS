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
cp docs/p1-gameplay.md docs/task-board.md docs/snapshot-history.md LICENSE "$stage/"
# The linked bilingual guide ends before developer commands and historical reports.
awk '/^<!-- end-packaged-guide -->$/ { found=1; exit } { print } END { if (!found) exit 1 }' \
    docs/mine-combat.md > "$stage/mine-combat.md"
sed 's|[.][.]/[.][.]/docs/||g' scripts/lan/README.md > "$stage/README.md"
cp scripts/lan/start.command "$stage/启动独立服.command"
cp scripts/lan/scenes.command "$stage/启动场景测试.command"
cp scripts/lan/start.command "$stage/start.sh"
chmod +x "$stage/start.sh" "$stage/启动独立服.command" "$stage/启动场景测试.command"
cp licenses/K4os.Compression.LZ4.txt licenses/SpaceWizards.Lidgren.Network.txt "$stage/licenses/"
runtime=$(plutil -extract runtimeOptions.includedFrameworks.0.version raw "$stage/app/ValleyServer.Lan.runtimeconfig.json")
packages=$(dotnet nuget locals global-packages --list --force-english-output)
runtime_dir="${packages#* }/microsoft.netcore.app.runtime.osx-arm64/$runtime"
# A native SDK can publish from its bundled runtime pack without downloading
# the NuGet package. Only use installed notices for the exact published version.
license="$runtime_dir/LICENSE.TXT"
notices="$runtime_dir/THIRD-PARTY-NOTICES.TXT"
if [ ! -s "$license" ] || [ ! -s "$notices" ]; then
    shared=$(dotnet --list-runtimes | awk -v version="$runtime" '
        $1 == "Microsoft.NETCore.App" && $2 == version {
            sub(/^[^[]*\[/, ""); sub(/\]$/, ""); print; exit
        }')
    if [ -n "$shared" ] && [ -d "$shared/$runtime" ]; then
        prefix=$(CDPATH= cd -P "$shared/../.." && pwd)
        for doc in "$prefix" "$prefix/../share/doc/dotnet"; do
            if [ -s "$doc/LICENSE.txt" ] && [ -s "$doc/ThirdPartyNotices.txt" ]; then
                license="$doc/LICENSE.txt"
                notices="$doc/ThirdPartyNotices.txt"
                break
            fi
        done
    fi
fi
if [ ! -s "$license" ] || [ ! -s "$notices" ]; then
    echo "Missing .NET $runtime notices. Install the matching SDK or restore Microsoft.NETCore.App.Runtime.osx-arm64 $runtime." >&2
    exit 1
fi
cp "$license" "$stage/licenses/dotnet.txt"
cp "$notices" "$stage/licenses/dotnet-third-party.txt"
if grep -Eiq 'Stardew|MonoGame|SMAPI|xTile' "$stage/app/ValleyServer.Lan.deps.json" ||
   find "$stage" \( -iname '*Stardew*' -o -iname '*MonoGame*' -o -iname '*.xnb' -o -iname 'Content' -o -type l \) | grep -q .; then
    echo "Unexpected dependencies in LAN package" >&2
    exit 1
fi
"$stage/启动独立服.command" --help
# The macOS zip utility omits the UTF-8 flag on the Chinese launcher's name.
dotnet run --file scripts/lan/Archive.cs -- "$stage" "$work/$name.zip"
mv "$work/$name.zip" "$root/dist/$name.zip"
(cd "$root/dist" && shasum -a 256 "$name.zip" > "$name.zip.sha256")
printf 'Built %s\n' "$root/dist/$name.zip"
