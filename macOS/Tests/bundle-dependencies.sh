#!/bin/sh
# Regression: a correctly signed, runnable host may carry an unused external load.
set -eu
here=$(CDPATH= cd -P "$(dirname "$0")" && pwd)
bundle=${1:-"$here/../../dist/ValleyManager.app"}
"$here/bundle-smoke.sh" "$bundle"
work=$(mktemp -d "${TMPDIR:-/tmp}/valley-deps.XXXXXX")
trap 'rm -rf "$work"' EXIT
copy="$work/Probe.app"
ditto "$bundle" "$copy"
# Set the test library's install name to a path outside the bundle without
# installing anything there. The second library records it as LC_LOAD_DYLIB.
printf 'int probe(void) { return 1; }\n' | clang -arch arm64 -dynamiclib -x c - \
    -install_name /opt/homebrew/lib/valley-test-only.dylib -o "$work/libprobe.dylib"
printf 'extern int probe(void); int invoke(void) { return probe(); }\n' | \
    clang -arch arm64 -dynamiclib -x c - -x none "$work/libprobe.dylib" \
    -o "$copy/Contents/Resources/Server/libextra.dylib"
codesign --force --sign - --timestamp=none "$copy"
if "$here/bundle-smoke.sh" "$copy" >"$work/check.log" 2>&1; then
    echo 'Accepted a bundle with an external load command' >&2
    exit 1
fi
grep -Fq 'libextra.dylib requires an external library: /opt/homebrew/lib/valley-test-only.dylib' \
    "$work/check.log" || { cat "$work/check.log" >&2; exit 1; }
echo 'PASS rejected signed host with external native dependency'
