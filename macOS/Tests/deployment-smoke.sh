#!/bin/sh
# Run trusted, previously verified builds on a second Mac. No SDK or game needed.
set -eu
if [ "$#" -ne 3 ]; then
    echo "Usage: $0 older.app current.app ValleyServer-Lan-osx-arm64" >&2
    exit 2
fi
PATH=/usr/bin:/bin:/usr/sbin:/sbin
export PATH
umask 077
old=$(cd -P "$1" && pwd)
new=$(cd -P "$2" && pwd)
cli=$(cd -P "$3" && pwd)
test "$(uname -m)" = arm64
test "$old" != "$new"
for app in "$old" "$new"; do
    codesign --verify --deep --strict "$app"
    info="$app/Contents/Info.plist"
    test "$(plutil -extract CFBundleIdentifier raw "$info")" = io.github.zh1zhi.valleyserver.manager
    test -x "$app/Contents/MacOS/ValleyManager"
    server="$app/Contents/Resources/Server"
    test -x "$server/ValleyServer.Lan"
    test -s "$server/libcoreclr.dylib"
    test -s "$server/libhostfxr.dylib"
    echo "Verified manager $(plutil -extract CFBundleShortVersionString raw "$info")"
done
test -x "$cli/start.sh"
for binary in ValleyServer.Lan ValleyServer.Lan.dll ValleyServer.Standalone.dll; do
    cmp "$cli/app/$binary" "$new/Contents/Resources/Server/$binary"
done

work=$(mktemp -d "${TMPDIR:-/tmp}/valley-deployment.XXXXXX")
work=$(cd -P "$work" && pwd)
pid=
cleanup() {
    if [ -n "$pid" ]; then
        kill -TERM "$pid" 2>/dev/null || true
        wait "$pid" || true
    fi
    rm -rf "$work"
}
trap cleanup EXIT
trap 'exit 1' HUP INT TERM
cd "$work"
# Give the CLI wrapper its own empty default directory, even if the user has a farm.
mkdir "CLI copy" home
cp "$cli/start.sh" "CLI copy/"
ditto "$cli/app" "CLI copy/app"
farm="$work/CLI copy/lan-data"
port=24649

exercise() {
    label=$1
    shift
    env -i PATH=/usr/bin:/bin HOME="$work/home" DOTNET_ROOT="$work/no-sdk" \
        "$@" --port "$port" --bind 127.0.0.1 --status-json >"$label.log" 2>&1 </dev/null &
    pid=$!
    attempts=0
    until grep -q '^@valley .*"event":"status"' "$label.log"; do
        if ! kill -0 "$pid" 2>/dev/null || [ "$attempts" -ge 100 ]; then
            echo "Failed to start $label or receive heartbeat. Check UDP $port." >&2
            exit 1
        fi
        attempts=$((attempts + 1))
        sleep 0.2
    done
    kill -TERM "$pid"
    rc=0
    wait "$pid" || rc=$?
    pid=
    test "$rc" -eq 0
    grep -q "^UDP 127.0.0.1:$port " "$label.log"
    sed -n 's/^@valley //p' "$label.log" | head -1 > "$label.ready"
    sed -n 's/^@valley //p' "$label.log" | tail -1 > "$label.saved"
    test "$(plutil -extract event raw "$label.ready")" = ready
    test "$(plutil -extract event raw "$label.saved")" = saved
    test "$(plutil -extract data raw "$label.ready")" = "$farm"
    test "$(plutil -extract online raw "$label.ready")" = 0
    test "$(plutil -extract maxPlayers raw "$label.ready")" = 3
    test "$(plutil -extract wallet raw "$label.ready")" = separate
    file=$(plutil -extract Current.File raw "$farm/current.json")
    saved=$(plutil -extract saveId raw "$label.saved" | tr -d '-')
    test "$file" = "snapshot-$saved.json"
    echo "$file" | grep -Eq '^snapshot-[0-9a-f]{32}\.json$'
    actual=$(shasum -a 256 "$farm/$file" | cut -c1-64 | tr a-f A-F)
    test "$actual" = "$(plutil -extract Current.Sha256 raw "$farm/current.json")"
    test "$(plutil -extract WorldId raw "$farm/$file")" = "$(plutil -extract worldId raw "$label.ready")"
    test "$(plutil -extract Revision raw "$farm/$file")" = "$(plutil -extract revision raw "$label.saved")"
    if [ "$label" = old ]; then
        cp "$farm/$file" before.json
    else
        cmp before.json "$farm/$file"
    fi
    echo "PASS $label heartbeat, save receipt and snapshot"
}
exercise old "$old/Contents/Resources/Server/ValleyServer.Lan" --data "$farm" --new-players 3 --new-wallet separate
exercise upgraded "$new/Contents/Resources/Server/ValleyServer.Lan" --data "$farm"
exercise cli "$work/CLI copy/start.sh"
echo "PASS idle snapshot unchanged across upgrade and CLI restart"
