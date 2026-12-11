#!/bin/sh
set -eu

root=$(CDPATH= cd -P "$(dirname "$0")" && pwd)
cd "$root"
if [ ! -x "$root/server/ValleyServer" ]; then
    echo 'Missing server/ValleyServer. Extract the release ZIP or run ./scripts/build.sh first.' >&2
    exit 1
fi

if [ -n "${VALLEY_GAME_PATH:-}" ]; then
    game=$VALLEY_GAME_PATH
elif [ -d ./runtime ]; then
    game=./runtime
else
    game="$HOME/Library/Application Support/Steam/steamapps/common/Stardew Valley"
fi
if [ -d "$game/Contents/MacOS" ]; then
    game="$game/Contents/MacOS"
fi
if [ ! -r "$game/Stardew Valley.dll" ]; then
    echo 'Missing Stardew Valley.dll. Place your Mac game folder beside start.sh as runtime/ or set VALLEY_GAME_PATH.' >&2
    exit 1
fi
if [ -n "${VALLEY_CONTENT_PATH:-}" ]; then
    content=$VALLEY_CONTENT_PATH
elif [ -d "$game/Content" ]; then
    content="$game/Content"
else
    content="$game/../Resources/Content"
fi
if [ ! -r "$content/Maps/Farm.xnb" ]; then
    echo 'Missing Maps/Farm.xnb. Set VALLEY_CONTENT_PATH to the local Content folder.' >&2
    exit 1
fi

export VALLEY_GAME_PATH="$game" VALLEY_CONTENT_PATH="$content"
export VALLEY_CONFIG_PATH="${VALLEY_CONFIG_PATH:-./config.json}"
# ValleyServer resolves relative save paths against the executable in server/.
export VALLEY_SAVES_PATH="${VALLEY_SAVES_PATH:-../saves}"
exec "$root/server/ValleyServer" "$@"
