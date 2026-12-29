#!/bin/sh
# The release has a flat app directory. A clean PATH does not remove absolute
# dylib references to a developer's package manager from a Mach-O image.
set -eu
cd "$1"
checked=0
for image in ValleyServer.Lan ./*.dylib; do
    commands=$(otool -arch arm64 -l "$image")
    # LC_ID_DYLIB identifies the image itself, not a library it loads.
    deps=$(printf '%s\n' "$commands" | awk '
        $1 == "cmd" { cmd = $2 }
        $1 == "name" && cmd ~ /^LC_.*_DYLIB$/ && cmd != "LC_ID_DYLIB" {
            sub(/^[[:space:]]*name /, ""); sub(/ \(offset [0-9]+\)$/, ""); print
        }')
    if [ -z "$deps" ]; then
        echo "Could not read ARM64 dependencies of $image" >&2
        exit 1
    fi
    while IFS= read -r dep; do
        case "$dep" in
            /System/Library/*|/usr/lib/*) continue ;;
            @rpath/*)
                if ! printf '%s\n' "$commands" | grep -Eq '^[[:space:]]*path @(loader_path|executable_path) \(offset '; then
                    echo "$image has no local search path for $dep" >&2
                    exit 1
                fi ;;
            @loader_path/*|@executable_path/*) ;;
            *) echo "$image requires an external library: $dep" >&2; exit 1 ;;
        esac
        file=${dep#*/}
        case "$file" in
            */*) echo "$image expects a library outside the app directory: $dep" >&2; exit 1 ;;
        esac
        if [ ! -f "$file" ] || [ -L "$file" ]; then
            echo "$image requires missing library $dep" >&2
            exit 1
        fi
    done <<EOF
$deps
EOF
    checked=$((checked + 1))
done
printf 'PASS %s ARM64 images use only macOS or bundled libraries\n' "$checked"
