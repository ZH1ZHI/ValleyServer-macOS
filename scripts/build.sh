#!/bin/sh
set -eu

root=$(CDPATH= cd -P "$(dirname "$0")/.." && pwd)
cd "$root"
game=${VALLEY_GAME_PATH:-"$HOME/Library/Application Support/Steam/steamapps/common/Stardew Valley"}
if [ -z "${VALLEY_GAME_PATH:-}" ] && [ -d "$root/runtime" ]; then
    game="$root/runtime"
fi
if [ -d "$game/Contents/MacOS" ]; then
    game="$game/Contents/MacOS"
fi
if [ ! -r "$game/Stardew Valley.dll" ]; then
    echo 'Set VALLEY_GAME_PATH to a local Mac installation of Stardew Valley 1.6.15 (24356).' >&2
    exit 1
fi
game=$(CDPATH= cd -P "$game" && pwd)
mkdir -p "$root/dist"
stage=$(mktemp -d "$root/dist/.build.XXXXXXXX")
trap 'rm -rf "$stage"' EXIT
trap 'exit 1' HUP INT TERM
package="$stage/ValleyServer-macos-arm64"
mkdir -p "$package/server"

dotnet publish "$root/src/ValleyServer/ValleyServer.csproj" -c Release -r osx-arm64 \
    --self-contained true -p:GameDirectory="$game" -p:DebugType=None -p:DebugSymbols=false \
    -p:ContinuousIntegrationBuild=true -p:PathMap="$root=/_/ValleyServer-macOS" -p:NuGetAudit=false \
    -o "$package/server"

cp "$root/start.sh" "$root/启动服务器.command" "$root/LICENSE" "$root/README.md" "$package/"
cp -R "$root/licenses" "$package/"
python3 - "$stage" <<'PY'
from pathlib import Path
from zipfile import ZIP_DEFLATED, ZipFile
import json
import sys

stage = Path(sys.argv[1])
package = stage / "ValleyServer-macos-arm64"
server = package / "server"
manifest = json.loads((server / "ValleyServer.deps.json").read_bytes())
target = manifest["targets"][manifest["runtimeTarget"]["name"]]
allowed = {"ValleyServer", "ValleyServer.deps.json", "ValleyServer.runtimeconfig.json"}
for library, assets in target.items():
    if library.split("/")[0] not in {"ValleyServer", "runtimepack.Microsoft.NETCore.App.Runtime.osx-arm64"}:
        raise SystemExit(f"Unexpected published dependency: {library}")
    for group in ("runtime", "native"):
        allowed.update(assets.get(group, {}))
unexpected = {p.relative_to(server).as_posix() for p in server.rglob("*") if p.is_file()} - allowed
if unexpected:
    raise SystemExit(f"Unexpected files in server package: {sorted(unexpected)}")

with ZipFile(stage / (package.name + ".zip"), "w", compression=ZIP_DEFLATED) as archive:
    for source in sorted(package.rglob("*")):
        if source.is_file():
            archive.write(source, source.relative_to(stage))
PY
mv -f "$stage/ValleyServer-macos-arm64.zip" "$root/dist/ValleyServer-macos-arm64.zip"
echo "$root/dist/ValleyServer-macos-arm64.zip"
