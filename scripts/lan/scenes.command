#!/bin/sh
set -eu
here=$(CDPATH= cd -P "$(dirname "$0")" && pwd)
exec "$here/app/ValleyServer.Lan" --data "$here/scene-test-data" --new-players 4 --new-wallet separate --new-scenes "$@"
