#!/bin/sh
set -eu
here=$(CDPATH= cd -P "$(dirname "$0")" && pwd)
# Offline operations use the scene save, but reject host-only defaults.
for option in "$@"; do
    case "$option" in
        --farm-report|--snapshot-report|--restore-to|--expand-players)
            exec "$here/app/ValleyServer.Lan" --data "$here/scene-test-data" "$@"
            ;;
    esac
done
exec "$here/app/ValleyServer.Lan" --data "$here/scene-test-data" --new-players 4 --new-wallet separate --new-scenes "$@"
