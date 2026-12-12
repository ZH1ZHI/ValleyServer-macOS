#!/bin/sh
set -eu
here=$(CDPATH= cd -P "$(dirname "$0")" && pwd)
exec "$here/app/ValleyServer.Lan" --data "$here/lan-data" "$@"
