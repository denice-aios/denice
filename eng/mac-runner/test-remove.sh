#!/bin/bash
# Focused checks for remove.sh's path and process guards, each in its own temporary HOME with a fake `gh` (no network,
# no GitHub change). Nothing outside the temporary folders is touched; only case "owned" deletes, and only its own folder.
set -uo pipefail
HERE=$(cd "$(dirname "$0")" && pwd -P)
ROOT=$(mktemp -d "${TMPDIR:-/tmp}/denice-remove-test.XXXXXX")
MARKER_TEXT="denice self-hosted osx-x64 runner (eng/mac-runner/start.sh)"
failures=0
mkdir -p "$ROOT/bin"
cat > "$ROOT/bin/gh" <<'GH'
#!/bin/bash
echo "gh $*" >> "$GH_LOG"
case "$*" in *"actions/runners --jq"*length*) echo 0 ;; esac
exit 0
GH
chmod +x "$ROOT/bin/gh"
newhome() { local h="$ROOT/$1"; mkdir -p "$h"; echo "$h"; }
mark() { printf '%s\n%s\n' "$MARKER_TEXT" "$(cd "$1" && pwd -P)" > "$1/.denice-runner-owned"; }
run() { HOME="$1" GH_LOG="$1.gh.log" PATH="$ROOT/bin:$PATH" bash "$HERE/remove.sh" > "$1.out" 2>&1; }
check() { if eval "$2"; then echo "ok   $1"; else echo "FAIL $1"; sed 's/^/     /' "$3" 2>/dev/null; failures=$((failures + 1)); fi; }

h=$(newhome sibling); mkdir "$h/actions-runner-denice-other" "$h/actions-runner-denice.bak"; touch "$h/actions-runner-denice-other/keep"
run "$h"; check "siblings of the owned name are left alone" '[ -f "$h/actions-runner-denice-other/keep" ] && [ -d "$h/actions-runner-denice.bak" ]' "$h.out"

h=$(newhome symlink); mkdir "$h/elsewhere"; mark "$h/elsewhere"; touch "$h/elsewhere/keep"; ln -s "$h/elsewhere" "$h/actions-runner-denice"
run "$h"; rc=$?; check "a symlinked folder is refused, link and target kept" '[ $rc -ne 0 ] && [ -L "$h/actions-runner-denice" ] && [ -f "$h/elsewhere/keep" ]' "$h.out"

h=$(newhome nomarker); mkdir "$h/actions-runner-denice"; touch "$h/actions-runner-denice/keep"
run "$h"; rc=$?; check "a folder without the marker is refused and kept" '[ $rc -ne 0 ] && [ -f "$h/actions-runner-denice/keep" ]' "$h.out"

h=$(newhome linkmarker); mkdir "$h/actions-runner-denice" "$h/m"; mark "$h/actions-runner-denice"; mv "$h/actions-runner-denice/.denice-runner-owned" "$h/m/x"; ln -s "$h/m/x" "$h/actions-runner-denice/.denice-runner-owned"
run "$h"; rc=$?; check "a symlinked marker is refused" '[ $rc -ne 0 ] && [ -d "$h/actions-runner-denice" ]' "$h.out"

h=$(newhome wrongmarker); mkdir "$h/actions-runner-denice" "$h/other"; printf '%s\n%s\n' "$MARKER_TEXT" "$h/other" > "$h/actions-runner-denice/.denice-runner-owned"
run "$h"; rc=$?; check "a marker naming another path is refused" '[ $rc -ne 0 ] && [ -d "$h/actions-runner-denice" ]' "$h.out"

h=$(newhome traversal); mkdir -p "$h/inner"; mkdir "$h/actions-runner-denice"; touch "$h/actions-runner-denice/keep"
HOME="$h/inner/.." GH_LOG="$h.gh.log" PATH="$ROOT/bin:$PATH" bash "$HERE/remove.sh" > "$h.out" 2>&1; rc=$?
check "a HOME with .. still needs the marker (unmarked folder kept)" '[ $rc -ne 0 ] && [ -f "$h/actions-runner-denice/keep" ]' "$h.out"

h=$(newhome relative); ( cd "$h" && HOME=. GH_LOG="$h.gh.log" PATH="$ROOT/bin:$PATH" bash "$HERE/remove.sh" > "$h.out" 2>&1 ); rc=$?
check "a relative HOME is refused" '[ $rc -ne 0 ]' "$h.out"

h=$(newhome stranger); mkdir "$h/actions-runner-denice"; mark "$h/actions-runner-denice"
( cd "$h" && exec -a "bash eng/mac-runner/start.sh" sleep 60 ) & stranger=$!
run "$h"; check "a start.sh-named process outside the folder is not stopped" 'kill -0 $stranger 2>/dev/null' "$h.out"; kill "$stranger" 2>/dev/null

h=$(newhome owned); mkdir "$h/actions-runner-denice" "$h/actions-runner-denice-other"; mark "$h/actions-runner-denice"; touch "$h/actions-runner-denice-other/keep"
mkdir -p "$h/actions-runner-denice/cache/dotnet/10.0.400" "$h/actions-runner-denice/cache/rustup" "$h/actions-runner-denice/cache/nuget/x/1.0.0"; touch "$h/actions-runner-denice/cache/dotnet/10.0.400/dotnet"
( cd "$h/actions-runner-denice" && exec -a "bash eng/mac-runner/start.sh" sleep 60 ) & mine=$!
sleep 1; run "$h"; rc=$?; sleep 1
check "the owned folder (with its tool cache) is removed, its start.sh stopped, the sibling kept" '[ $rc -eq 0 ] && [ ! -e "$h/actions-runner-denice" ] && [ -f "$h/actions-runner-denice-other/keep" ] && ! kill -0 $mine 2>/dev/null' "$h.out"
check "the variable and registration cleanup ran through gh" 'grep -q "variable delete DENICE_MAC_INTEL_HEAD" "$h.gh.log"' "$h.gh.log"

echo "test-remove.sh: $failures failure(s); temporary folders left in $ROOT"
[ "$failures" -eq 0 ]
