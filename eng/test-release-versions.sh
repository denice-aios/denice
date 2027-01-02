#!/usr/bin/env bash
# Tests eng/release-versions.sh, offline, against a scratch product repository and a local bare registry holding the
# release-versions branch, one permanent file per assignment, never merged into a product branch:
#   1. Merge order: an integration whose predecessor is not yet assigned waits (exit 75) and saves nothing, even when
#      its job runs first; then each takes the next patch in working's order.
#   2. A retry, and a rerun after a lost response, return the original assignment with no second record.
#   3. Another writer winning between the read and the push: the writer reads again, and either finds its own
#      assignment (the same candidate) or appends after the winner's change.
#   4. A cancelled build keeps its number; the next integration advances.
#   5. A new series starts at its start.json patch, or 0.
#   6. Refusals: a commit off working's first-parent line or before the base, a record with another tree, product,
#      series or file name, two records for one commit, an invalid start, an unreachable registry.
#   7. The registry only ever grows by ordinary pushes: each commit's parent is the previous one, and no record changes.
#   8. lookup returns the verified assignment, and VERSION_FILE holds eng/compute-build-id.sh's fields.
#   Then: promotions, the version action's registry step and the release job's ownership check; the import of the
#   numbers issued before the registry (once, stopping on ambiguity, never filling a number left unissued below the
#   first patch, refused after a rollback) and the real import's shape; a registry started before imported and carried;
#   independent products; every working push assigned in merge order by a workflow GitHub never cancels while CI's
#   runs on working stay one at a time; the App's secrets only in the release-versions environment and the back-merge's
#   dry proof only on working; the 9999 boundary. And urgent fixes into main: the same counter, racing an integration;
#   back-merges to dev, fast and working carrying the fix's number with no new number, tag or delivery; the next
#   integration and its promotion; a minor advance and numeric order across series; the trusted job's verified no-ops
#   for promotions and synchronizations and its refusals; a failed promotion never becoming an urgent fix.
#   Last, the migration of that registry to one history file, versions.json: the same answers and receipts, once; later
#   records appended as entries by concurrent writers and after a lost response; and every rewritten history refused.
#   Finally, merge order across a synchronization on a migrated registry: a back-merge of an urgent fix and the next
#   integration, both run before the integration landed ahead of them, wait for it; then each takes its place in order.
set -euo pipefail
# The git stand-in below is a bash script: a startup file named by BASH_ENV would run in it and could print into the
# commit ids the tests capture, so none is read.
unset BASH_ENV

here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
fail() { echo "test-release-versions.sh: FAIL $*" >&2; exit 1; }
ok() { echo "test-release-versions.sh: ok  $*"; }
script="$here/release-versions.sh"
# The product in the registry: this repository's, from its one source (eng/release-versions-import.json, which the
# workflows read too), and a neutral second product for the independence and refusal cases. Exported for the cases run
# through bash -c.
command -v yq > /dev/null || fail "yq is needed to read the workflows"
product=$(jq -er .product "$here/release-versions-import.json")
[[ $product =~ ^[a-z0-9][a-z0-9.-]*$ ]] || fail "eng/release-versions-import.json names no valid product: '$product'"
export product second_product=example-product
# git, with the moments around a push taken over by flag files in $work and nothing else changed, so the script's own
# push runs for real:
#   before-push    a command run once, first: another writer that wins the race;
#   lost-response  the push lands, but the script is told that it failed;
#   crash          the push lands, then the script is killed before it answers.
# and around a read of the registry:
#   on-second-clone  a command run once, just before the second clone after the file appears: a writer that lands
#                    while a reader waits.
real_git=$(command -v git)
mkdir "$work/bin"
cat > "$work/bin/git" <<EOF
#!/usr/bin/env bash
if [[ " \$* " == *" clone "* ]] && [ -f "$work/on-second-clone" ]; then
  if [ -f "$work/on-second-clone.armed" ]; then
    other=\$(cat "$work/on-second-clone"); rm -f "$work/on-second-clone" "$work/on-second-clone.armed"
    bash -c "\$other" > /dev/null 2>&1 || exit 97
  else
    touch "$work/on-second-clone.armed"
  fi
fi
if [[ " \$* " == *" push "* ]]; then
  if [ -f "$work/before-push" ]; then
    other=\$(cat "$work/before-push"); mv "$work/before-push" "$work/before-push.done"
    bash -c "\$other" > /dev/null 2>&1 || exit 97
  fi
  "$real_git" "\$@" || exit \$?
  if [ -f "$work/lost-response" ]; then mv "$work/lost-response" "$work/lost-response.done"; exit 1; fi
  if [ -f "$work/crash" ]; then mv "$work/crash" "$work/crash.done"; kill -9 \$PPID; exit 1; fi
  exit 0
fi
exec "$real_git" "\$@"
EOF
chmod +x "$work/bin/git"
export PATH="$work/bin:$PATH"
identity() { git -C "$1" config user.email test@example.invalid; git -C "$1" config user.name test; git -C "$1" config commit.gpgsign false; }
# validate_shim <repository> [python]: the repository's eng/work/validate.py, beside its copy of the script, as the
# writer's checkout holds it: this checkout's own reader and checks ($here/work/validate.py), loaded unchanged, with any
# stand-in appended; never committed (info/exclude).
validate_shim() {
  mkdir -p "$1/eng/work"
  grep -qx 'eng/work/' "$1/.git/info/exclude" 2> /dev/null || echo 'eng/work/' >> "$1/.git/info/exclude"
  { printf '%s\n' 'import importlib.util' \
      "_spec = importlib.util.spec_from_file_location(\"validate_rules\", \"$here/work/validate.py\")" \
      '_rules = importlib.util.module_from_spec(_spec)' '_spec.loader.exec_module(_rules)' \
      'globals().update({k: v for k, v in vars(_rules).items() if not k.startswith("__")})'
    printf '%s\n' "${2:-}"; } > "$1/eng/work/validate.py"
}
# tools_into <repository>: the scripts an integration's writer runs, as the workflows place them.
tools_into() { mkdir -p "$1/eng"; cp "$here/compute-build-id.sh" "$here/release-versions.sh" "$1/eng/"; validate_shim "$1"; }
# record_for <branch> [previous] [destination] [source]: writes the branch's change record into $repo (validate.py
# change_record: destination and source 1001 unless given, previous 0), printing its path.
record_for() {
  python3 -IB - "$here/work" "$repo" "$1" "${2:-0}" "${3:-1001}" "${4:-1001}" <<'PY'
import sys
from pathlib import Path
sys.path.insert(0, sys.argv[1])
import validate
path, text = validate.change_record(sys.argv[5], sys.argv[6], sys.argv[3], sys.argv[4])
target = Path(sys.argv[2]) / path
target.parent.mkdir(parents=True, exist_ok=True)
target.write_text(text, encoding="utf-8")
print(path)
PY
}

# added_by <commit>: the change of the one record the commit adds over its first parent.
added_by() { basename "$(git -C "$repo" diff --name-only "$1^1" "$1" -- docs/changes/)" .json; }

repo="$work/product"
git init -q -b working "$repo"; identity "$repo"
props() { mkdir -p "$repo/eng"; printf '<Project>\n  <PropertyGroup>\n    <DeniceMajorMinor>%s</DeniceMajorMinor>\n  </PropertyGroup>\n</Project>\n' "$1" > "$repo/eng/version.props"; }
commit() { echo "$1" > "$repo/$1.txt"; git -C "$repo" add -A; git -C "$repo" commit -q -m "$1"; git -C "$repo" rev-parse HEAD; }
# integrate <name> [from]: a feature branch with two commits (from working's tip, or the given commit), the second adding
# the branch's change record (record_for), merged into working (its first parent is the previous tip). integrate_legacy:
# the same with no record, an integration made before identifiers (at or before a registry's base, for its import).
integrate() {
  git -C "$repo" switch -q -c "$1" "${2:-working}"
  commit "$1-a" > /dev/null; [ -n "${NO_RECORD:-}" ] || record_for "$1" > /dev/null; commit "$1-b" > /dev/null
  git -C "$repo" switch -q working
  git -C "$repo" merge -q --no-ff -m "merge $1" "$1"
  git -C "$repo" rev-parse HEAD
}
integrate_legacy() { NO_RECORD=1 integrate "$@"; }
props 0.2
tools_into "$repo"
commit start > /dev/null
base=$(git -C "$repo" rev-parse HEAD)

# The registry: a bare repository whose release-versions branch starts with start.json.
new_registry() {
  registry="$(mktemp -d "$work/registry.XXXX")"
  local seed; seed="$(mktemp -d "$work/seed.XXXX")"
  git init -q --bare -b release-versions "$registry"
  git init -q -b release-versions "$seed"; identity "$seed"
  local series='{"0.2": 41}'
  if [ $# -ge 1 ]; then series=$1; fi
  jq -n --arg b "${2:-$base}" --argjson s "$series" --arg p "${3:-$product}" '{product: $p, base: $b, series: $s}' > "$seed/start.json"
  git -C "$seed" add start.json; git -C "$seed" commit -q -m start
  git -C "$seed" push -q "$registry" release-versions
}
assign() { (cd "$repo" && "$script" assign "$registry" "$product" "$@"); }
lookup() { (cd "$repo" && "$script" lookup "$registry" "$product" "$@"); }
value() { sed -n "s/^$1=//p" <<< "$2"; }
count() { git -C "$registry" ls-tree -r --name-only release-versions assignments 2> /dev/null | wc -l | tr -d ' '; }
head_of() { git -C "$registry" rev-parse release-versions; }
refused() { # refused <what> <code> <command...>
  local what=$1 code=$2; shift 2
  local before; before=$(head_of)
  set +e; "$@" > "$work/out" 2> "$work/err"; local got=$?; set -e
  [ "$got" = "$code" ] || fail "$what: exit $got, expected $code ($(cat "$work/err"))"
  [ "$(head_of)" = "$before" ] || fail "$what changed the registry"
}

# 1. Merge order. A and B both integrate; B's job runs first.
new_registry
a=$(integrate a); b=$(integrate b)
tip=$(git -C "$repo" rev-parse working)
refused "B before its predecessor A" 75 assign "$b" "$tip" 2 1
grep -q "waiting for $a" "$work/err" || fail "the wait did not name A: $(cat "$work/err")"
out=$(assign "$a" "$tip" 1 1)
[ "$(value height "$out")" = 41 ] && [ "$(value major_minor "$out")" = 0.2 ] || fail "A got $(value major_minor "$out").$(value height "$out")"
a_receipt=$(value registry "$out")
[ "$a_receipt" = "$(head_of)" ] || fail "A's receipt is not the registry commit that added it: $out"
out=$(assign "$b" "$tip" 2 1)
[ "$(value height "$out")" = 42 ] || fail "B got $(value height "$out")"
b_receipt=$(value registry "$out")
[ "$b_receipt" = "$(head_of)" ] && [ "$b_receipt" != "$a_receipt" ] || fail "B's receipt: $out"
# After B, a retry and a lookup of A still give the registry commit that added A, not the registry's tip.
[ "$(value registry "$(assign "$a" "$tip" 1 1)")" = "$a_receipt" ] || fail "A's retry after B gave another receipt"
[ "$(value registry "$(lookup "$a")")" = "$a_receipt" ] || fail "A's lookup after B gave another receipt"
ok "a later integration waits for its predecessor, then each takes the next patch in merge order"

# 2. A retry returns the original; so does a rerun after a lost response.
before=$(head_of)
[ "$(value height "$(assign "$b" "$tip" 2 2)")" = 42 ] || fail "a retry of B changed its number"
[ "$(head_of)" = "$before" ] || fail "a retry wrote to the registry"
c=$(integrate c); tip=$(git -C "$repo" rev-parse working)
# The push lands but its answer is lost: the writer reads the registry again and finds its own record.
touch "$work/lost-response"
out=$(assign "$c" "$tip" 3 1)
[ -f "$work/lost-response.done" ] || fail "the lost response was not simulated"
[ "$(value height "$out")" = 43 ] && [ "$(count)" = 3 ] || fail "after a lost response C got '$(value height "$out")' with $(count) records"
# The push lands and the writer is killed before it answers: a rerun returns the original.
c2=$(integrate c2); tip=$(git -C "$repo" rev-parse working)
touch "$work/crash"
set +e; assign "$c2" "$tip" 30 1 > /dev/null 2>&1; crashed=$?; set -e
[ "$crashed" != 0 ] && [ -f "$work/crash.done" ] && [ "$(count)" = 4 ] || fail "the crash was not simulated ($crashed, $(count) records)"
out=$(assign "$c2" "$tip" 30 2)
[ "$(value height "$out")" = 44 ] && [ "$(count)" = 4 ] || fail "the rerun after a crash got '$(value height "$out")' with $(count) records"
[ "$(git -C "$registry" show release-versions:assignments/0.2/44.json | jq -r '.run + " " + .attempt')" = "30 1" ] \
  || fail "the record does not keep the run and attempt that made it"
ok "a retry, a lost response and a crash after the push return the original assignment with no second record"

# 3. Another writer wins between the read and the push.
d=$(integrate d); tip=$(git -C "$repo" rev-parse working)
# The same candidate: another writer assigns D first; this writer's push is refused, it reads again and finds D's record.
echo "cd '$repo' && '$script' assign '$registry' $product $d $tip 4 9" > "$work/before-push"
out=$(assign "$d" "$tip" 4 1)
[ -f "$work/before-push.done" ] || fail "the other writer did not run"
[ "$(value height "$out")" = 45 ] && [ "$(count)" = 5 ] || fail "two writers of D left $(count) records, D at $(value height "$out")"
[ "$(git -C "$registry" show release-versions:assignments/0.2/45.json | jq -r .attempt)" = 9 ] || fail "D's record is not the winner's"
# Another change lands first: this writer reads again and appends after it.
e=$(integrate e); tip=$(git -C "$repo" rev-parse working)
other=$(mktemp -d "$work/other.XXXX")
echo "git clone -q --branch release-versions '$registry' '$other/r' && cd '$other/r' && git config user.email t@example.invalid && git config user.name t && echo promoted > promotions.txt && git add promotions.txt && git commit -q -m promotion && git push -q origin release-versions" > "$work/before-push"
out=$(assign "$e" "$tip" 5 1)
git -C "$registry" show release-versions:promotions.txt > /dev/null 2>&1 || fail "the other writer's change was lost"
[ "$(value height "$out")" = 46 ] || fail "after another writer won, E got '$(value height "$out")'"
ok "when another writer wins, the writer reads again and finds or appends its assignment"

# 4. A cancelled build keeps its number.
f=$(integrate f); g=$(integrate g); tip=$(git -C "$repo" rev-parse working)
assign "$f" "$tip" 6 1 > /dev/null   # F's build is cancelled after this; its number stays taken.
[ "$(value height "$(assign "$g" "$tip" 7 1)")" = 48 ] || fail "the integration after a cancelled one did not advance"
ok "a cancelled build keeps its number and the next integration advances"

# 5. A new series.
props 0.3; record_for series-0.3 > /dev/null; git -C "$repo" add -A; git -C "$repo" commit -q -m "0.3"
h=$(integrate h); tip=$(git -C "$repo" rev-parse working)
refused "H before the 0.3 commit" 75 assign "$h" "$tip" 8 1
[ "$(value height "$(assign "$(git -C "$repo" rev-parse "$h^1")" "$tip" 8 1)")" = 0 ] || fail "a new series did not start at 0"
out=$(assign "$h" "$tip" 9 1)
[ "$(value major_minor "$out")" = 0.3 ] && [ "$(value height "$out")" = 1 ] || fail "H got $(value major_minor "$out").$(value height "$out")"
ok "a new series starts at 0 and continues in merge order"

# 7. Only ordinary appends: a linear history whose records never change once written.
prev=""
while read -r rev; do
  if [ -n "$prev" ]; then
    [ "$(git -C "$registry" rev-parse "$rev^")" = "$prev" ] || fail "registry commit $rev does not follow $prev"
    git -C "$registry" diff --name-status "$prev" "$rev" | grep -v '^A' && fail "registry commit $rev changed or removed a file"
  fi
  prev=$rev
done < <(git -C "$registry" rev-list --reverse release-versions)
grep -q -- "--force\|+HEAD\|push -f" "$script" && fail "the script can force a push"
ok "the registry only grows by ordinary pushes and no record ever changes"

# 8. lookup, and the version file.
out=$(VERSION_FILE="$work/version.json" lookup "$b")
[ "$(value height "$out")" = 42 ] && [ "$(value registry "$out")" = "$b_receipt" ] || fail "lookup of B: $out"
[ "$(head_of)" != "$b_receipt" ] || fail "no assignment arrived after B, so the receipt check proves nothing"
[ "$(jq -c . "$work/version.json")" = "{\"major_minor\":\"0.2\",\"height\":42,\"hash\":\"${b:0:7}\"}" ] || fail "version file $(cat "$work/version.json")"
ok "lookup returns the verified assignment and writes the commit's version file"
# A reader waiting for its number (RELEASE_VERSIONS_WAIT): lookup of an integration not assigned yet exits 75; waiting,
# it reads the registry again and returns the number once the assignment lands between two reads.
w=$(integrate w); tip=$(git -C "$repo" rev-parse working)
refused "a lookup before its assignment" 75 lookup "$w"
refused "a waiting lookup that never sees it" 75 env RELEASE_VERSIONS_WAIT=2x0 bash -c 'cd "$1" && "$2" lookup "$3" "$product" "$4"' \
  _ "$repo" "$script" "$registry" "$w"
echo "cd '$repo' && '$script' assign '$registry' $product $w $tip 40 1" > "$work/on-second-clone"
out=$(cd "$repo" && RELEASE_VERSIONS_WAIT=3x0 "$script" lookup "$registry" "$product" "$w") || fail "the waiting lookup failed"
[ ! -e "$work/on-second-clone" ] && [ "$(value commit "$out")" = "$w" ] && [ "$(value major_minor "$out").$(value height "$out")" = 0.3.2 ] \
  || fail "the waiting lookup did not return the assignment that landed while it waited: $out"
refused "an invalid wait" 1 env RELEASE_VERSIONS_WAIT=forever bash -c 'cd "$1" && "$2" lookup "$3" "$product" "$4"' _ "$repo" "$script" "$registry" "$w"
ok "a waiting reader returns the number that lands while it waits"

# 9. Promotion: fast and dev merge working's B with merge commits of their own. The registry, the source branch and the
# lineage give B's number, also when the version file has expired; a stale copy, another branch, another source, a
# contradicting tag and a downgrade are refused, and a historical release keeps its number.
git -C "$repo" switch -q -c fast "$base"
git -C "$repo" merge -q --no-ff -m "promote B to fast" "$b"
fast=$(git -C "$repo" rev-parse HEAD)
git -C "$repo" switch -q -c dev "$base"
git -C "$repo" merge -q --no-ff -m "promote fast to dev" "$fast"
dev=$(git -C "$repo" rev-parse HEAD)
git -C "$repo" switch -q -c main "$base"
git -C "$repo" merge -q --no-ff -m "promote dev to main" "$dev"
main=$(git -C "$repo" rev-parse HEAD)
git -C "$repo" switch -q working
working_tip=$(git -C "$repo" rev-parse working)
# source_of <promoted> <destination> <source tip> [tag]
source_of() { (cd "$repo" && "$script" source "$registry" "$product" "$@"); }
refused_source() { # refused_source <what> <promoted> <destination> <source tip> [tag]: refused, and no version file written
  local what=$1 file="$work/refused.json"; shift
  rm -f "$file"
  refused "$what" 1 env VERSION_FILE="$file" bash -c 'cd "$1" && shift && "$@"' _ "$repo" "$script" source "$registry" "$product" "$@"
  [ ! -e "$file" ] || fail "$what wrote a version file"
}
build() { (cd "$repo" && DENICE_RELEASE_BRANCH="$1" GITHUB_OUTPUT='' env -u CI -u GITHUB_RUN_ID -u GITHUB_RUN_ATTEMPT \
  eng/compute-build-id.sh "$1" "$2" "$3"); }
expect_tag() { [ "$(value tag "$2")" = "$1" ] || fail "the build is $(value tag "$2"), expected $1"; }
for case in "fast $fast $working_tip" "dev $dev $fast" "main $main $dev"; do
  read -r destination promoted tip <<< "$case"
  [ "$promoted" != "$b" ] && [ "$(git -C "$repo" rev-parse "$promoted^{tree}")" = "$(git -C "$repo" rev-parse "$b^{tree}")" ] \
    || fail "the promotion is not a different commit with the same tree"
  expired="$work/expired-$destination.json"   # no version file: the artifact has expired
  out=$(VERSION_FILE="$expired" source_of "$promoted" "$destination" "$tip")
  [ "$(value height "$out")" = 42 ] && [ "$(value commit "$out")" = "$b" ] || fail "the promotion's source: $out"
  [ "$(value registry "$out")" = "$b_receipt" ] || fail "the promotion to $destination gave another receipt than B's: $out"
  [ "$(jq -c . "$expired")" = "{\"major_minor\":\"0.2\",\"height\":42,\"hash\":\"${b:0:7}\"}" ] || fail "the restored file $(cat "$expired")"
done
expect_tag 0.2.42-internal "$(build fast "$work/expired-fast.json" "$fast")"
expect_tag 0.2.42-pre-release "$(build dev "$work/expired-dev.json" "$dev")"
expect_tag 0.2.42 "$(build main "$work/expired-main.json" "$main")"
# A version file that exists must hold exactly the registry's assignment, and is left as it was when it does not.
cp "$work/expired-fast.json" "$work/kept.json"
VERSION_FILE="$work/kept.json" source_of "$fast" fast "$working_tip" > /dev/null || fail "a matching version file was refused"
for stale in '{"major_minor":"0.2","height":41,"hash":"'"${b:0:7}"'"}' '{"major_minor":"0.2","height":42,"hash":"abcdef0"}' \
  '{"major_minor":"0.3","height":42,"hash":"'"${b:0:7}"'"}' '' '{'; do
  printf '%s' "$stale" > "$work/stale.json"; cp "$work/stale.json" "$work/stale.before"
  refused "a version file holding '$stale'" 1 env VERSION_FILE="$work/stale.json" bash -c 'cd "$1" && shift && "$@"' _ "$repo" "$script" source "$registry" "$product" "$fast" fast "$working_tip"
  cmp -s "$work/stale.json" "$work/stale.before" || fail "a refused version file was overwritten"
done
# Another source: a change on fast after the promotion, a commit with B's tree outside B's history, and the base.
git -C "$repo" switch -q fast
commit fast-only > /dev/null
changed=$(git -C "$repo" rev-parse HEAD)
git -C "$repo" switch -q working
orphan=$(git -C "$repo" commit-tree -m "B's tree, unrelated history" "$b^{tree}")
refused_source "a promotion with a change of its own" "$changed" fast "$working_tip"
refused_source "B's tree outside B's history" "$orphan" fast "$working_tip"
refused_source "a promotion of the base" "$base" fast "$working_tip"
# Another branch: dev promoted from a fast that never held B, and a destination that is not fast, dev or main.
refused_source "a source branch that never held B" "$dev" dev "$base"
refused_source "the destination working" "$fast" working "$working_tip"
# Release tags: one naming the assignment passes; one contradicting it is refused; one at or before the base is
# historical and keeps its number.
source_of "$fast" fast "$working_tip" 0.2.42-internal > /dev/null || fail "a tag naming the assignment was refused"
refused_source "a tag contradicting the assignment" "$fast" fast "$working_tip" 0.2.41-internal
refused_source "a tag of another series" "$fast" fast "$working_tip" 0.3.42-internal
refused_source "a malformed tag" "$fast" fast "$working_tip" v42
out=$(source_of "$base" main "$working_tip" 0.1.7)
[ "$(value historical "$out")" = 0.1.7 ] || fail "a historical release: $out"
# A downgrade: B (0.2.42) still has valid ancestry, but a later version is already on the destination.
for later in 0.2.43-internal 0.3.0-internal; do
  git -C "$repo" tag "$later" "$working_tip"
  refused_source "promoting 0.2.42 after $later" "$fast" fast "$working_tip"
  git -C "$repo" tag -d "$later" > /dev/null
done
git -C "$repo" tag 0.3.0-pre-release "$working_tip"   # another destination's tag does not count
source_of "$fast" fast "$working_tip" > /dev/null || fail "a tag on dev blocked a promotion to fast"
git -C "$repo" tag 0.2.42-internal "$fast"            # the same version again is not a downgrade
source_of "$fast" fast "$working_tip" 0.2.42-internal > /dev/null || fail "the same version again was refused"
git -C "$repo" tag -d 0.3.0-pre-release 0.2.42-internal > /dev/null
ok "a promotion carries its integration's number through fast, dev and main, verified by branch, lineage and tag"

# 10. The action's own registry step, run as the workflow runs it (.github/actions/ci-version-file, step registry).
command -v yq > /dev/null || fail "yq is needed to read the action"
yq -r '.runs.steps[] | select(.id == "registry") | .run' "$here/../.github/actions/ci-version-file/action.yml" > "$work/step.sh"
[ -s "$work/step.sh" ] || fail "the action has no registry step"
git -C "$repo" update-ref refs/remotes/origin/working "$working_tip"
git -C "$repo" update-ref refs/remotes/origin/fast "$fast"
git -C "$repo" update-ref refs/remotes/origin/dev "$dev"
git -C "$repo" update-ref refs/remotes/origin/main "$main"
yq -r '.jobs.release.steps[] | select(.id == "ownership") | .run' "$here/../.github/workflows/ci.yml" > "$work/publication.sh"
[ -s "$work/publication.sh" ] || fail "missing publication check"
publish_check() {
  (cd "$repo" && env -u BASH_ENV RUNNER_TEMP="$work" REGISTRY="$registry" GITHUB_SHA="$1" BEFORE="$(git rev-parse "$1^1")" \
    GITHUB_REF_NAME="$2" TAG="$3" DENICE_ASSET_VERSION="$4" bash -e "$work/publication.sh")
}
# The step reads the product from the checkout's eng/release-versions-import.json: here a copy, never committed.
cp "$here/release-versions-import.json" "$repo/eng/"
for case in "fast $fast" "dev $dev" "main $main"; do
  read -r destination promoted <<< "$case"
  identity=$(build "$destination" "$work/expired-$destination.json" "$promoted")
  tag=$(value tag "$identity")
  version=$(value version "$identity")
  publish_check "$promoted" "$destination" "$tag" "$version" > /dev/null || fail "publication rejected $tag"
done
refused "wrong publication tag" 1 publish_check "$main" main 0.2.43 "$version"
refused "wrong publication version" 1 publish_check "$main" main "$tag" "0.2.42+abcdef0"
rm "$repo/eng/release-versions-import.json"
ok "publication verifies the packaged version and tag against the registry again"
# step <event> <ref> <destination> <commit> <release> <version file>
step() {
  mkdir -p "$work/runner"; : > "$work/summary"
  (cd "$repo" && env -u BASH_ENV REGISTRY="$registry" PRODUCT="$product" VERSION_FILE="$6" COMMIT="$4" RELEASE="$5" EVENT="$1" \
    GITHUB_REF="$2" DENICE_RELEASE_BRANCH="$3" BEFORE="$(git rev-parse --verify --quiet "$4^1" || true)" MERGE_GROUP_BASE="" \
    GITHUB_SHA="$working_tip" GITHUB_RUN_ID=7 GITHUB_RUN_ATTEMPT=1 \
    RUNNER_TEMP="$work/runner" GITHUB_STEP_SUMMARY="$work/summary" GITHUB_OUTPUT="$work/runner/output" bash -e "$work/step.sh")
}
rm -f "$work/step-fast.json"
step push refs/heads/fast fast "$fast" "" "$work/step-fast.json" > /dev/null || fail "the action refused an untagged promotion"
[ "$(jq -c '.height' "$work/step-fast.json")" = 42 ] && grep -q "registry assignment 0.2.42" "$work/summary" \
  || fail "the action's promotion: $(cat "$work/step-fast.json" "$work/summary")"
step push refs/heads/dev dev "$dev" 0.2.42-internal "$work/step-fast.json" > /dev/null || fail "the action refused a matching tag"
refused "the action with a contradicting tag" 1 step push refs/heads/dev dev "$dev" 0.2.41-internal "$work/step-fast.json"
refused "the action with a stale version file" 1 step push refs/heads/fast fast "$fast" "" "$work/stale.json"
step push refs/heads/main main "$base" 0.1.7 "$work/step-historical.json" > /dev/null || fail "the action refused a historical release"
grep -q "predates the registry" "$work/summary" || fail "the historical release was not reported: $(cat "$work/summary")"
[ ! -e "$work/step-historical.json" ] || fail "a historical release wrote a version file"
# A promotion retried after its version file was saved but before its release: B (W) went to fast as $fast, released as
# 0.2.42-internal. dev's push $dev first finds that release (number commit $fast); the retry finds $dev's saved file and
# no release; with the file expired it finds the release again. Every attempt builds from the registry-verified file:
# W's number, W's hash and B's receipt. The action's compute step is run as the workflow runs it.
yq -r '.runs.steps[] | select(.id == "compute") | .run' "$here/../.github/actions/ci-version-file/action.yml" > "$work/compute.sh"
[ -s "$work/compute.sh" ] || fail "the action has no compute step"
git -C "$repo" tag 0.2.42-internal "$fast"
# attempt <release> <number commit> <version file>: the registry step, then the compute step with its output.
attempt() {
  : > "$work/runner/output"
  step push refs/heads/dev dev "$dev" "$1" "$3" > "$work/attempt-step" || return 1
  (cd "$repo" && env -u CI GITHUB_OUTPUT='' CHANNEL=dev FILE="$3" NUMBER_COMMIT="$2" RELEASE="$1" \
    DENICE_RELEASE_BRANCH=dev VERIFIED="$(sed -n 's/^verified=//p' "$work/runner/output")" bash -e "$work/compute.sh")
}
expected="{\"major_minor\":\"0.2\",\"height\":42,\"hash\":\"${b:0:7}\"}"
rm -f "$work/dev-version.json"
first=$(attempt 0.2.42-internal "$fast" "$work/dev-version.json") || fail "the first dev attempt failed"
[ "$(value registry "$(cat "$work/attempt-step")")" = "$b_receipt" ] || fail "the first dev attempt's receipt: $(cat "$work/attempt-step")"
[ "$(value version "$first")" = "0.2.42-pre-release+${b:0:7}" ] || fail "the first dev attempt: $first"
[ "$(jq -c . "$work/dev-version.json")" = "$expected" ] || fail "the first dev attempt saved $(cat "$work/dev-version.json")"
retry=$(attempt "" "$dev" "$work/dev-version.json") || fail "the dev retry on its saved file failed"
[ "$(value registry "$(cat "$work/attempt-step")")" = "$b_receipt" ] || fail "the dev retry's receipt: $(cat "$work/attempt-step")"
[ "$(jq -c . "$work/dev-version.json")" = "$expected" ] || fail "the dev retry changed its file: $(cat "$work/dev-version.json")"
[ "$(value version "$retry")" = "$(value version "$first")" ] || fail "the dev retry is $(value version "$retry"), the first was $(value version "$first")"
rm -f "$work/dev-version.json"   # the saved file has expired: the release is found again
expired=$(attempt 0.2.42-internal "$fast" "$work/dev-version.json") || fail "the dev retry with its file expired failed"
[ "$(value registry "$(cat "$work/attempt-step")")" = "$b_receipt" ] && [ "$(jq -c . "$work/dev-version.json")" = "$expected" ] \
  && [ "$(value version "$expired")" = "$(value version "$first")" ] || fail "the dev retry with its file expired: $expired"
# With no registry the compute step is unchanged: the release's number and its commit's hash.
off=$(cd "$repo" && rm -f "$work/dev-off.json" && env -u CI GITHUB_OUTPUT='' CHANNEL=dev FILE="$work/dev-off.json" NUMBER_COMMIT="$fast" \
  RELEASE=0.2.42-internal DENICE_RELEASE_BRANCH=dev VERIFIED="" bash -e "$work/compute.sh") || fail "the registry-off build failed"
[ "$(value version "$off")" = "0.2.42-pre-release+${fast:0:7}" ] || fail "the registry-off build changed: $off"
# A saved file naming another hash, source or number is refused, the earlier channel's commit included.
for other in "$fast" "$changed" "$orphan"; do
  jq -n --arg h "${other:0:7}" '{major_minor: "0.2", height: 42, hash: $h}' > "$work/dev-other.json"
  refused "a dev retry whose file names ${other:0:7}" 1 step push refs/heads/dev dev "$dev" "" "$work/dev-other.json"
done
jq -n --arg h "${b:0:7}" '{major_minor: "0.2", height: 41, hash: $h}' > "$work/dev-other.json"
refused "a dev retry whose file names another number" 1 step push refs/heads/dev dev "$dev" "" "$work/dev-other.json"
# The earlier channel's tag is no publication on dev: with 0.2.43-pre-release already released, the push carrying
# 0.2.42-internal is a downgrade; only 0.2.42-pre-release on $dev itself makes it a redeploy.
git -C "$repo" tag 0.2.43-pre-release "$working_tip"
refused "a dev promotion below 0.2.43-pre-release carrying the fast tag" 1 step push refs/heads/dev dev "$dev" 0.2.42-internal "$work/dev-down.json"
git -C "$repo" tag 0.2.42-pre-release "$fast"
refused "a dev tag on another commit" 1 step push refs/heads/dev dev "$dev" 0.2.42-pre-release "$work/dev-down.json"
git -C "$repo" tag -d 0.2.42-pre-release > /dev/null; git -C "$repo" tag 0.2.42-pre-release "$dev"
: > "$work/runner/output"
step push refs/heads/dev dev "$dev" 0.2.42-pre-release "$work/dev-redeploy.json" > /dev/null || fail "the redeploy of 0.2.42-pre-release on dev was refused"
[ "$(sed -n 's/^verified=//p' "$work/runner/output")" = false ] || fail "a redeploy did not keep its own release tag"
git -C "$repo" tag -d 0.2.42-internal 0.2.43-pre-release 0.2.42-pre-release > /dev/null
out=$(step push refs/heads/working "" "$b" "" "$work/step-working.json") || fail "the action's working assignment failed"
[ "$(value height "$out")" = 42 ] || fail "the action's working assignment: $out"
before=$(head_of)
step pull_request refs/pull/12/merge "" "$fast" "" "$work/step-pr.json" > /dev/null || fail "the action failed a pull request"
[ "$(head_of)" = "$before" ] && [ ! -e "$work/step-pr.json" ] || fail "a pull request touched the registry"
# gated <event> <ref> <destination> <commit> <version file> [registry]: the step as a pull request or queue runs it.
gated() {
  (cd "$repo" && env -u BASH_ENV REGISTRY="${6:-$registry}" PRODUCT="$product" VERSION_FILE="$5" COMMIT="$4" RELEASE="" EVENT="$1" \
    GITHUB_REF="$2" DENICE_RELEASE_BRANCH="$3" BEFORE="" MERGE_GROUP_BASE="$(git rev-parse --verify --quiet "$4^1" || true)" \
    GITHUB_SHA="$4" GITHUB_RUN_ID=7001 GITHUB_RUN_ATTEMPT=1 \
    RUNNER_TEMP="$work/runner" GITHUB_STEP_SUMMARY="$work/summary" GITHUB_OUTPUT="$work/runner/output" bash -e "$work/step.sh")
}
# A development pull request to working never reads the registry, even when it is unreachable.
rm -f "$work/dev-pr.json"
gated pull_request refs/pull/16/merge working "$b" "$work/dev-pr.json" "$work/no-registry.git" > /dev/null 2>&1 \
  || fail "a pull request to working reached the registry"
[ ! -e "$work/dev-pr.json" ] || fail "a pull request to working wrote a version file"
# The PR, its working queue and the permanent working push can all save version-<same sha>.
# The real lookup must avoid the artifact store entirely, regardless of arrival order.
yq -r '.runs.steps[] | select(.id == "find") | .run' "$here/../.github/actions/ci-version-file/action.yml" > "$work/find.sh"
mkdir -p "$work/find/bin"
cat > "$work/find/bin/gh" <<'GH'
#!/usr/bin/env bash
set -eu
case "$*" in
  *actions/artifacts*|'run download '*) echo "unexpected artifact lookup" >&2; exit 1 ;;
  *tags\?*|*releases\?*) echo '[[]]' ;;
  *) exit 2 ;;
esac
GH
chmod +x "$work/find/bin/gh"
found_file="$work/find/ci-version-file/version.json"
for target in fast dev main; do
  env PATH="$work/find/bin:$PATH" WORKFLOW=.github/workflows/ci.yml REGISTRY="$registry" REPOSITORY=example/product \
    REPOSITORY_ID=1 PR_HEAD="$b" BEFORE="" GITHUB_EVENT_NAME=pull_request VERSION_PREFIX=version- DENICE_RELEASE_BRANCH="$target" \
    RUNNER_TEMP="$work/find" GITHUB_OUTPUT="$work/find/output" GITHUB_STEP_SUMMARY="$work/find/summary" bash "$work/find.sh" \
    || fail "promotion to $target tried to read saved artifacts"
  [ ! -e "$found_file" ] || fail "promotion copied a saved artifact"
done
ok "registered promotions never look up version artifacts"
# Promotion pull requests and queues aimed at fast, dev and main with the head's version file expired: the step reads
# the existing assignment back, without writing to the registry, and compute builds under it with both full commit ids.
for case in "fast $fast" "dev $dev" "main $dev"; do
  read -r target merged <<< "$case"
  for run in "pull_request refs/pull/16/merge $b" "merge_group refs/heads/gh-readonly-queue/$target/pr-16-${b:0:7} $merged"; do
    read -r event ref head <<< "$run"
    file="$work/gated-$target-$event.json"; rm -f "$file"
    before=$(head_of)
    gated "$event" "$ref" "$target" "$head" "$file" > /dev/null || fail "a $event aimed at $target did not recover the assignment"
    [ "$(head_of)" = "$before" ] || fail "a $event aimed at $target wrote to the registry"
    [ "$(jq -c . "$file")" = "{\"major_minor\":\"0.2\",\"height\":42,\"hash\":\"${b:0:7}\"}" ] \
      || fail "the $event aimed at $target recovered $(cat "$file")"
    # The channel as ci.yml gives it: pr-<number> for a pull request, merge-queue for a queue run.
    if [ "$event" = pull_request ]; then channel=pr-16 tag=0.2.42-pr-16.7001.1; else channel=merge-queue tag=0.2.42-merge-queue; fi
    out=$(cd "$repo" && env -u CI GITHUB_OUTPUT='' DENICE_RELEASE_BRANCH="$target" GITHUB_RUN_ID=7001 GITHUB_RUN_ATTEMPT=1 \
      TESTED_COMMIT="$merged" eng/compute-build-id.sh "$channel" "$file" "$head") || fail "the $event build aimed at $target failed"
    [ "$(value channel "$out")" = "$channel" ] || fail "the $event build's channel: $out"
    [ "$(value tag "$out")" = "$tag" ] || fail "the $event build's tag: $out"
    # The number and its hash are B's, the assignment's own; the commit this run tested follows in full.
    [ "$(value patch "$out")" = 42 ] && [ "$(value hash "$out")" = "${b:0:7}" ] || fail "the $event build's number: $out"
    [ "$(value tested "$out")" = "$merged" ] || fail "the $event build's tested commit: $out"
  done
  # A saved file cannot substitute for registry verification, even if it happens to be correct.
  for event in pull_request merge_group; do
    file="$work/gated-$target-$event.json"
    head=$b
    if [ "$event" = merge_group ]; then head=$merged; fi
    refused "a $event with a file but no registry" 1 gated "$event" refs/heads/test "$target" "$head" "$file" "$work/no-registry.git"
    jq '.height = 41' "$file" > "$file.stale"
    refused "a $event with a stale file" 1 gated "$event" refs/heads/test "$target" "$head" "$file.stale"
  done
done
# A head with no assignment still fails, and its build is refused with no version file: a promotion never computes a
# new number.
rm -f "$work/gated-missing.json"
refused "a promotion pull request whose head has no assignment" 1 gated pull_request refs/pull/16/merge fast "$changed" "$work/gated-missing.json"
[ ! -e "$work/gated-missing.json" ] || fail "a head with no assignment got a version file"
if (cd "$repo" && env -u CI GITHUB_OUTPUT='' DENICE_RELEASE_BRANCH=fast GITHUB_RUN_ID=7001 GITHUB_RUN_ATTEMPT=1 \
  TESTED_COMMIT="$fast" eng/compute-build-id.sh pr-16 "$work/gated-missing.json" "$changed") > /dev/null 2> "$work/err"; then
  fail "a promotion pull request with no assignment was built"
fi
grep -q "no version assignment" "$work/err" || fail "the missing assignment was not named: $(cat "$work/err")"
ok "the action's registry step reads working's assignment, verifies promotion pushes and tags, recovers an expired number read-only for promotion pull requests and queues, and leaves development pull requests alone"

# 6. Refusals.
tip=$(git -C "$repo" rev-parse working)
refused "a feature-branch commit" 1 assign "$(git -C "$repo" rev-parse a)" "$tip" 1 1
refused "the base itself" 1 assign "$base" "$tip" 1 1
refused "an unknown working tip" 1 assign "$b" "0000000000000000000000000000000000000000" 1 1
refused "a commit with no record" 75 lookup "$(git -C "$repo" rev-parse a)"
i=$(integrate i); tip=$(git -C "$repo" rev-parse working)
for identity_case in "0 1" "1 0" "x 1" "1 -1" "1"; do
  # shellcheck disable=SC2086 # the run and attempt, as separate words
  refused "run and attempt '$identity_case'" 1 assign "$i" "$tip" $identity_case
done
# editor: a fresh clone of the registry to change by hand. tamper <jq filter> [path]: B's record (or the given file)
# changed and pushed.
editor() { edit="$(mktemp -d "$work/edit.XXXX")/r"; git clone -q --branch release-versions "$registry" "$edit"; identity "$edit"; }
tamper() {
  editor
  local path=${2:-assignments/0.2/42.json}
  jq "$1" "$edit/$path" > "$work/t" && mv "$work/t" "$edit/$path"
  git -C "$edit" commit -qam tamper && git -C "$edit" push -q origin release-versions
}
snapshot=$(head_of)
restore() { git -C "$registry" update-ref refs/heads/release-versions "$snapshot"; }
for filter in '.tree = "1111111111111111111111111111111111111111"' ".product = \"$second_product\"" '.series = "0.3"' '.patch = 41' \
  '.commit = "'"$a"'"' 'del(.run)'; do
  tamper "$filter"
  refused "a record changed by $filter" 1 lookup "$b"
  restore
done
editor
jq '.patch = 99' "$edit/assignments/0.2/42.json" > "$edit/assignments/0.2/99.json"
git -C "$edit" add -A && git -C "$edit" commit -qm duplicate && git -C "$edit" push -q origin release-versions
refused "two records for one commit" 1 lookup "$b"
grep -q "two records" "$work/err" || fail "the duplicate was not named: $(cat "$work/err")"
restore
tamper '.base = "nothex"' start.json
refused "an invalid start" 1 lookup "$b"
restore
refused "an unreachable registry" 1 bash -c 'cd "$1" && "$2" lookup "$3" "$product" "$4"' _ "$repo" "$script" "$work/missing.git" "$b"
refused "another product" 1 bash -c 'cd "$1" && "$2" lookup "$3" "$second_product" "$4"' _ "$repo" "$script" "$registry" "$b"
ok "off-line, pre-base, tampered, duplicated, invalid and unreachable cases are refused without writing"

# The equal-height collision: two branches with equal first-parent counts get distinct permanent numbers.
# Both branches start from the same commit and reach the same height; x merges first, then y.
start=$(git -C "$repo" rev-parse working)
new_registry '{"0.3": 3}' "$start"
x=$(integrate x "$start"); y=$(integrate y "$start"); tip=$(git -C "$repo" rev-parse working)
[ "$(git -C "$repo" rev-list --first-parent --count "$start..x")" = "$(git -C "$repo" rev-list --first-parent --count "$start..y")" ] \
  || fail "the branches do not have equal heights"
first=$(value height "$(assign "$x" "$tip" 10 1)"); second=$(value height "$(assign "$y" "$tip" 11 1)")
[ "$first" = 3 ] && [ "$second" = 4 ] || fail "equal-height branches got $first and $second"
ok "branches with equal heights get distinct numbers, in merge order"

# The migration (eng/release-versions.sh import), rehearsed on fixture commits shaped as desktop's history: three
# working integrations were issued 0.2.39, 0.2.40 and 0.2.48 before the registry, each version carrying its merged pull
# request head's hash (+<carried>), and working's first parent goes straight from 40 to 48. 41 to 47 were never issued:
# no record may ever hold them, and the next integration takes 49. Run numbers here are fixtures; the real import is
# eng/release-versions-import.json.
repo="$work/migration"
git init -q -b working "$repo"; identity "$repo"
props 0.2
tools_into "$repo"
commit migration-start > /dev/null
p39=$(integrate_legacy i39); p40=$(integrate_legacy i40); p48=$(integrate_legacy i48)
feature=$(git -C "$repo" rev-parse i40~1)   # a commit of the i40 branch, never on working's first-parent line
registry="$work/migration-registry.git"
git init -q --bare -b release-versions "$registry"
# import_file <file> <patch:commit:run>...: an import of the given integrations, each carrying its second parent (a
# commit that is no merge carries its parent). BASE replaces the base, the last integration.
import_file() {
  local file=$1 entry patch target run records='[]'; shift
  for entry in "$@"; do
    IFS=: read -r patch target run <<< "$entry"
    records=$(jq -c --argjson n "$patch" --arg c "$target" --arg h "$(git -C "$repo" rev-parse --verify --quiet "$target^2" || git -C "$repo" rev-parse "$target^1")" \
      --arg r "$run" '. + [{patch: $n, commit: $c, carried: $h, run: $r, attempt: "1", evidence: ("fixture run " + $r)}]' <<< "$records")
  done
  jq -n --arg p "$product" --arg b "${BASE:-$p48}" --argjson s '{"0.2": 49}' --argjson r "$records" \
    '{product: $p, base: $b, series: $s, records: $r}' > "$file"
}
import_into() { (cd "$repo" && "$script" import "$registry" "$product" "$1"); }
history="39:$p39:101 40:$p40:102 48:$p48:103"
# The import stops on ambiguity before anything is pushed: the registry branch stays missing.
for case in "two commits for 40|39:$p39:101 40:$p40:102 40:$p48:103" "one commit for 40 and 48|39:$p39:101 40:$p40:102 48:$p40:103" \
  "a commit off working's first-parent line|39:$p39:101 40:$feature:102 48:$p48:103" "a number at the first patch|39:$p39:101 40:$p40:102 49:$p48:103"; do
  what=${case%%|*}
  # shellcheck disable=SC2086
  import_file "$work/ambiguous.json" ${case#*|}
  set +e; import_into "$work/ambiguous.json" > /dev/null 2> "$work/err"; got=$?; set -e
  [ "$got" = 1 ] || fail "an import with $what: exit $got"
  [ -z "$(git -C "$registry" for-each-ref refs/heads)" ] || fail "an import with $what reached the registry"
done
# shellcheck disable=SC2086 # the entries, one argument each
BASE=$p40 import_file "$work/after-base.json" $history
set +e; import_into "$work/after-base.json" > /dev/null 2>&1; got=$?; set -e
[ "$got" = 1 ] && [ -z "$(git -C "$registry" for-each-ref refs/heads)" ] || fail "an import with a number after its base was accepted"
# shellcheck disable=SC2086
import_file "$work/import.json" $history
jq --arg h "$p48" '.records[0].carried = $h' "$work/import.json" > "$work/foreign-carried.json"
set +e; import_into "$work/foreign-carried.json" > /dev/null 2>&1; got=$?; set -e
[ "$got" = 1 ] && [ -z "$(git -C "$registry" for-each-ref refs/heads)" ] || fail "an import carrying a hash outside its commit's history was accepted"
# The import: one commit by an ordinary push, which starts the branch.
out=$(import_into "$work/import.json") || fail "the import failed: $out"
imported=$(head_of)
[ "$(git -C "$registry" rev-list --count release-versions)" = 1 ] || fail "the import is not one registry commit"
[ "$(value imported "$out")" = '{"0.2":[39,40,48]}' ] || fail "the import named $(value imported "$out")"
git -C "$registry" log -1 --format=%B release-versions | grep -q "0.2.40: $p40, run 102 attempt 1 (fixture run 102)" \
  || fail "the import's evidence: $(git -C "$registry" log -1 --format=%B release-versions)"
for pair in "39 $p39" "40 $p40" "48 $p48"; do
  read -r patch target <<< "$pair"
  out=$(VERSION_FILE="$work/imported-$patch.json" lookup "$target") || fail "0.2.$patch did not import"
  carried=$(git -C "$repo" rev-parse --short=7 "$target^2")
  [ "$(value height "$out")" = "$patch" ] && [ "$(value hash "$out")" = "$carried" ] && [ "$(value registry "$out")" = "$imported" ] \
    || fail "0.2.$patch after the import: $out"
  [ "$(jq -c . "$work/imported-$patch.json")" = "{\"major_minor\":\"0.2\",\"height\":$patch,\"hash\":\"$carried\"}" ] \
    || fail "0.2.$patch's version file is not its issued number and carried hash: $(cat "$work/imported-$patch.json")"
done
# A repeat import changes nothing; an import that differs in any way is refused on the started registry.
out=$(import_into "$work/import.json") || fail "a repeat import failed: $out"
[ "$(value imported "$out")" = unchanged ] && [ "$(head_of)" = "$imported" ] || fail "a repeat import wrote to the registry"
# shellcheck disable=SC2086
import_file "$work/more.json" $history "45:$p40:104"
refused "an import that adds 45" 1 import_into "$work/more.json"
jq '.records[1].run = "999"' "$work/import.json" > "$work/other-run.json"
refused "an import that names another run" 1 import_into "$work/other-run.json"
ok "the import stops on ambiguity before pushing, writes one commit once, and gives each number its issued carried hash"

# 41 to 47 stay unused: the next integration takes 49, and no record below 49 that start.json does not import holds up,
# whether appended, put in by a rewritten start.json, or by an assignment.
next=$(integrate next)
[ "$(value height "$(assign "$next" "$next" 105 1)")" = 49 ] || fail "the integration after the import did not take 49"
[ "$(value hash "$(lookup "$next")")" = "${next:0:7}" ] || fail "a new assignment's hash is not its own commit's"
snapshot=$(head_of)
gap=$(integrate gap)
for patch in 41 47; do
  editor
  mkdir -p "$edit/assignments/0.2"
  jq -n --arg p "$product" --argjson n "$patch" --arg c "$gap" --arg t "$(git -C "$repo" rev-parse "$gap^{tree}")" \
    --arg pre "$(git -C "$repo" rev-parse "$gap^1")" \
    '{product: $p, series: "0.2", patch: $n, commit: $c, tree: $t, predecessor: $pre, run: "106", attempt: "1"}' \
    > "$edit/assignments/0.2/$patch.json"
  git -C "$edit" add -A && git -C "$edit" commit -qm "fill $patch" && git -C "$edit" push -q origin release-versions
  refused "0.2.$patch appended in the never-issued range" 1 lookup "$gap"
  refused "every reader after 0.2.$patch was appended" 1 lookup "$p39"
  grep -q "not one start.json imports" "$work/err" || fail "0.2.$patch was refused for another reason: $(cat "$work/err")"
  restore
done
tamper '.imported["0.2"] += [45]' start.json
refused "a start.json rewritten to import 45" 1 lookup "$p40"
restore
tamper '.series["0.2"] = 41' start.json
refused "a start.json rewritten to reopen 41" 1 lookup "$p40"
restore
editor
jq '.carried = "'"$p48"'"' "$edit/assignments/0.2/49.json" > "$work/t" 2> /dev/null && mv "$work/t" "$edit/assignments/0.2/49.json"
git -C "$edit" commit -qam "carried on a new number" && git -C "$edit" push -q origin release-versions
refused "a new number naming carried" 1 lookup "$next"
restore
[ "$(value height "$(assign "$gap" "$gap" 107 1)")" = 50 ] || fail "the next integration did not take 50"
ok "41 to 47 are never given: 49 and 50 come next, and a record put in the gap is refused by every reader"

# Rollback: the import reverted by an ordinary commit is refused by every reader; the numbers stay issued.
snapshot=$(head_of)
editor
git -C "$edit" revert --no-edit "$imported" > /dev/null || fail "the import could not be reverted"
git -C "$edit" push -q origin release-versions || fail "the revert could not be pushed"
refused "a rolled-back import" 1 lookup "$p48"
refused "an assignment after the rollback" 1 assign "$(integrate late)" "$(git -C "$repo" rev-parse working)" 108 1
restore
[ "$(value height "$(lookup "$p48")")" = 48 ] || fail "the restored registry lost 48"
# Promotions in the migrated registry: a redeploy of 0.2.39 is not a downgrade; a new promotion of 40 after 48 is.
git -C "$repo" switch -q -c dev "$next"; dev_tip=$(git -C "$repo" rev-parse HEAD)
git -C "$repo" switch -q -c main-39 "$(git -C "$repo" rev-parse "$p39^1")"
git -C "$repo" merge -q --no-ff -m "main: 0.2.39" "$p39"; main39=$(git -C "$repo" rev-parse HEAD)
git -C "$repo" switch -q -c main-40 "$(git -C "$repo" rev-parse "$p40^1")"
git -C "$repo" merge -q --no-ff -m "main: 40 again" "$p40"; main40=$(git -C "$repo" rev-parse HEAD)
git -C "$repo" switch -q working
git -C "$repo" tag 0.2.39 "$main39"; git -C "$repo" tag 0.2.48 "$p48"
out=$(cd "$repo" && "$script" source "$registry" "$product" "$main39" main "$dev_tip" 0.2.39) || fail "the redeploy of 0.2.39 was refused"
[ "$(value height "$out")" = 39 ] || fail "the redeploy of 0.2.39: $out"
refused "a new promotion of 0.2.40 after 0.2.48" 1 bash -c 'cd "$1" && "$2" source "$3" "$product" "$4" main "$5"' _ "$repo" "$script" "$registry" "$main40" "$dev_tip"
git -C "$repo" tag -d 0.2.39 0.2.48 > /dev/null
ok "a rolled-back import is refused and the counter never goes back; promotions keep the imported numbers"

# A registry started before imported and carried existed: start.json names no imported
# numbers and no record names carried. Its records below the first patch, put in by an ordinary commit of its own, keep
# holding up, each version's hash is its commit's, and the next integration takes the first patch. Records issued then
# name no change, so their integrations were made before identifiers (integrate_legacy); the next one adds its own.
o2=$(integrate_legacy o2); o3=$(integrate_legacy o3); o4=$(integrate_legacy o4)
new_registry '{"0.2": 5}' "$o4" "$second_product"
editor
mkdir -p "$edit/assignments/0.2"
for pair in "2 $o2 201" "3 $o3 202" "4 $o4 203"; do
  read -r patch target run <<< "$pair"
  jq -n --arg p "$second_product" --argjson n "$patch" --arg c "$target" --arg t "$(git -C "$repo" rev-parse "$target^{tree}")" \
    --arg pre "$(git -C "$repo" rev-parse "$target^1")" --arg r "$run" \
    '{product: $p, series: "0.2", patch: $n, commit: $c, tree: $t, predecessor: $pre, run: $r, attempt: "1"}' \
    > "$edit/assignments/0.2/$patch.json"
done
git -C "$edit" add -A && git -C "$edit" commit -qm "records issued before the registry" && git -C "$edit" push -q origin release-versions
older() { (cd "$repo" && "$script" "$1" "$registry" "$second_product" "${@:2}"); }
[ "$(git -C "$registry" show release-versions:start.json | jq 'has("imported")')" = false ] || fail "the fixture's start.json names imported"
for pair in "2 $o2" "3 $o3" "4 $o4"; do
  read -r patch target <<< "$pair"
  out=$(VERSION_FILE="$work/older-$patch.json" older lookup "$target") || fail "the older registry's $patch does not hold up"
  [ "$(value height "$out")" = "$patch" ] && [ "$(value hash "$out")" = "${target:0:7}" ] || fail "the older registry's $patch: $out"
  [ "$(jq -c . "$work/older-$patch.json")" = "{\"major_minor\":\"0.2\",\"height\":$patch,\"hash\":\"${target:0:7}\"}" ] \
    || fail "the older registry's $patch version file: $(cat "$work/older-$patch.json")"
done
o5=$(integrate o5)
[ "$(value height "$(older assign "$o5" "$o5" 204 1)")" = 5 ] || fail "the older registry's next integration did not take 5"
[ "$(value height "$(older lookup "$o2")")" = 2 ] || fail "the older registry's 2 changed after an assignment"
ok "a registry without imported or carried keeps its records, their own hashes and its next number"

# The real import (eng/release-versions-import.json), checked as the script reads it: this repository's product, one
# record per number and per commit, every number below the first patch, and the base the last imported integration.
# The most recent integration need not have the highest patch: working received 41 after 48.
real="$here/release-versions-import.json"
python3 -IB - "$real" "$product" <<'PYTHON'
import json
import re
import sys

with open(sys.argv[1], encoding="utf-8") as source:
    data = json.load(source)
if data["product"] != sys.argv[2] or len(data["series"]) != 1:
    sys.exit("Expected this product and exactly one release series")
first = next(iter(data["series"].values()))
records = data["records"]
for key in ("patch", "commit"):
    if len({r[key] for r in records}) != len(records):
        sys.exit(f"Duplicate {key} in the release import")
for record in records:
    for field in ("commit", "carried"):
        if not re.fullmatch("[0-9a-f]{40}", record[field]):
            sys.exit(f"Invalid {field} for patch {record['patch']}")
    for field in ("run", "attempt"):
        if not re.fullmatch("[1-9][0-9]*", record[field]):
            sys.exit(f"Invalid {field} for patch {record['patch']}")
    if record["commit"] == record["carried"] or not 0 <= record["patch"] < first:
        sys.exit(f"Invalid source or number for patch {record['patch']}")
if records[-1]["commit"] != data["base"]:
    sys.exit("The base must be the last imported integration")
if first != max(r["patch"] for r in records) + 1:
    sys.exit("The first patch must follow the highest imported number")
PYTHON
ok "the real import is a valid import: $(jq -c '[.records[].patch]' "$real") below $(jq -c .series "$real")"

# Independent products, each with its own sequence: two registries, one per product, and the same allocator. Advancing one
# product leaves the other's registry untouched, the same commit may hold the same number in both, and each keeps its
# own receipt.
start=$(git -C "$repo" rev-parse working)
new_registry '{"0.2": 7}' "$start" "$second_product"; second_registry=$registry
new_registry '{"0.2": 7}' "$start" "$product"; product_registry=$registry
for_product() { local registry=$1 product=$2 command=$3; shift 3; (cd "$repo" && "$script" "$command" "$registry" "$product" "$@"); }
tip_of() { git -C "$1" rev-parse release-versions; }
u=$(integrate u); v=$(integrate v); tip=$(git -C "$repo" rev-parse working)
# One way: $second_product advances first; $product is untouched, then takes the same number for the same commit.
product_before=$(tip_of "$product_registry")
out=$(for_product "$second_registry" "$second_product" assign "$u" "$tip" 61 1)
[ "$(value height "$out")" = 7 ] || fail "$second_product's U: $out"; second_u=$(value registry "$out")
[ "$(tip_of "$product_registry")" = "$product_before" ] || fail "advancing $second_product changed $product's registry"
if for_product "$product_registry" "$product" lookup "$u" > /dev/null 2>&1; then fail "$product holds $second_product's assignment"; fi
second_before=$(tip_of "$second_registry")
out=$(for_product "$product_registry" "$product" assign "$u" "$tip" 71 1)
[ "$(value height "$out")" = 7 ] || fail "$product's U: $out"; product_u=$(value registry "$out")
[ "$(tip_of "$second_registry")" = "$second_before" ] || fail "advancing $product changed $second_product's registry"
[ "$product_u" != "$second_u" ] || fail "the two products share a receipt"
[ "$(value registry "$(for_product "$second_registry" "$second_product" lookup "$u")")" = "$second_u" ] || fail "$second_product's receipt for U changed"
# The other way: $product advances first with V; $second_product is untouched, then takes the same number.
second_before=$(tip_of "$second_registry")
out=$(for_product "$product_registry" "$product" assign "$v" "$tip" 72 1)
[ "$(value height "$out")" = 8 ] || fail "$product's V: $out"; product_v=$(value registry "$out")
[ "$(tip_of "$second_registry")" = "$second_before" ] || fail "advancing $product changed $second_product's registry"
if for_product "$second_registry" "$second_product" lookup "$v" > /dev/null 2>&1; then fail "$second_product holds $product's assignment"; fi
product_before=$(tip_of "$product_registry")
out=$(for_product "$second_registry" "$second_product" assign "$v" "$tip" 62 1)
[ "$(value height "$out")" = 8 ] || fail "$second_product's V: $out"
[ "$(tip_of "$product_registry")" = "$product_before" ] || fail "advancing $second_product changed $product's registry"
[ "$(value registry "$(for_product "$product_registry" "$product" lookup "$v")")" = "$product_v" ] || fail "$product's receipt for V changed"
[ "$(value registry "$(for_product "$product_registry" "$product" lookup "$u")")" = "$product_u" ] || fail "$product's receipt for U changed"
# Neither product's registry is read as the other's.
before_second=$(tip_of "$second_registry") before_product=$(tip_of "$product_registry")
if for_product "$second_registry" "$product" lookup "$u" > /dev/null 2>&1; then fail "$product read $second_product's registry"; fi
if for_product "$product_registry" "$second_product" assign "$v" "$tip" 63 1 > /dev/null 2>&1; then fail "$second_product wrote to $product's registry"; fi
[ "$(tip_of "$second_registry")" = "$before_second" ] && [ "$(tip_of "$product_registry")" = "$before_product" ] \
  || fail "a refused cross-product call changed a registry"
ok "two products advance independently: the same numbers in both, each with its own receipt, neither registry touched by the other"

# Every working push is assigned in merge order (#319), while CI's GPU, VM and completion jobs stay one at a time. CI's
# runs on working share one concurrency group (ci.yml, evaluated here as GitHub evaluates it: string literals, contexts,
# ==, &&, ||, !, format), which runs one at a time and keeps one pending run: a newer push cancels the pending older one.
# The assign job is in .github/workflows/release-number.yml, which has no concurrency group, so GitHub never cancels it.
cat > "$work/group.py" <<'PY'
import json, re, sys
TOKEN = re.compile(r"\s*(?:(?P<str>'(?:[^']|'')*')|(?P<op>==|!=|&&|\|\||[!(),])|(?P<name>[A-Za-z_][\w.-]*))")
def tokens(text):
    at, out = 0, []
    while at < len(text.rstrip()):
        found = TOKEN.match(text, at)
        if not found:
            raise SystemExit(f"cannot read {text[at:]!r}")
        out.append(("str", found.group("str")[1:-1].replace("''", "'")) if found.group("str") else
                   ("op", found.group("op")) if found.group("op") else ("name", found.group("name")))
        at = found.end()
    return out
def text_of(value):
    return "" if value is None else str(value).lower() if isinstance(value, bool) else str(value)
def evaluate(text, context):
    items, position = tokens(text) + [("end", None)], [0]
    def peek():
        return items[position[0]]
    def take():
        position[0] += 1
        return items[position[0] - 1]
    def truthy(value):
        return value not in (None, False, 0, "")
    def primary():
        kind, value = take()
        if kind == "str":
            return value
        if (kind, value) == ("op", "("):
            inner = either()
            take()
            return inner
        if (kind, value) == ("op", "!"):
            return not truthy(primary())
        if kind == "name" and peek() == ("op", "("):
            take()
            args = [either()]
            while peek() == ("op", ","):
                take()
                args.append(either())
            take()
            if value != "format":
                raise SystemExit(f"unknown function {value}")
            return re.sub(r"\{(\d+)\}", lambda m: text_of(args[1 + int(m.group(1))]), args[0])
        if kind == "name":
            if value in ("true", "false", "null"):
                return {"true": True, "false": False, "null": None}[value]
            current = context
            for part in value.split("."):
                current = current.get(part) if isinstance(current, dict) else None
            return current
        raise SystemExit(f"unexpected {value!r}")
    def compare():
        left = primary()
        while peek() in (("op", "=="), ("op", "!=")):
            op, right = take()[1], primary()
            same = (left.lower() == right.lower()) if isinstance(left, str) and isinstance(right, str) else left == right
            left = same if op == "==" else not same
        return left
    def both():
        left = compare()
        while peek() == ("op", "&&"):
            take()
            right = compare()
            left = right if truthy(left) else left
        return left
    def either():
        left = both()
        while peek() == ("op", "||"):
            take()
            right = both()
            left = left if truthy(left) else right
        return left
    return either()
template, context = sys.argv[1], {"github": json.loads(sys.argv[2])}
context.update(json.loads(sys.argv[3]) if len(sys.argv) > 3 else {})   # other contexts, such as steps
print(re.sub(r"\$\{\{(.*?)\}\}", lambda m: text_of(evaluate(m.group(1), context)), template))
PY
ci="$here/../.github/workflows/ci.yml"
numbering="$here/../.github/workflows/release-number.yml"
evaluate() { python3 -I "$work/group.py" "$@"; }
push_event() { printf '{"event_name": "push", "ref": "refs/heads/%s", "sha": "%s", "run_id": "%s"}' "$1" "$2" "$3"; }
group=$(yq -r '.concurrency.group' "$ci") cancel=$(yq -r '.concurrency["cancel-in-progress"]' "$ci")
for at in 1 2 3; do
  groups[at]=$(evaluate "$group" "$(push_event working "$(printf '%040x' "$at")" "$at")")
  [ "$(evaluate "$cancel" "$(push_event working "$(printf '%040x' "$at")" "$at")")" = false ] || fail "a working push cancels a running one"
done
[ "${groups[1]}" = ci-refs/heads/working ] && [ "${groups[2]}" = "${groups[1]}" ] && [ "${groups[3]}" = "${groups[1]}" ] \
  || fail "working pushes do not share one queue: ${groups[*]}"
[ "$(evaluate "$group" '{"event_name": "pull_request", "ref": "refs/pull/7/merge", "event": {"pull_request": {"number": 7}}}')" = ci-pr-7 ] \
  || fail "a pull request's group changed"
# The jobs that must stay one at a time on working run only under that group: none has a group of its own.
for job in work-complete record gpu-linux gpu-windows gpu-proof-save linux-start linux-stop windows-start windows-stop; do
  [ "$(yq -r ".jobs[\"$job\"] | has(\"concurrency\")" "$ci")" = false ] || fail "ci.yml's $job has a concurrency group of its own"
done
[ "$(yq -r '.jobs | has("assign")' "$ci")" = false ] || fail "ci.yml holds an assign job, which a dropped run would lose"
# The assign workflow: every protected push to working, never grouped, so never cancelled.
[ "$(yq -r '.on.push.branches | join(" ")' "$numbering")" = working ] || fail "release-number.yml does not run on every push to working"
[ "$(yq -r '[.concurrency, .jobs[].concurrency] | map(select(. != null)) | length' "$numbering")" = 0 ] \
  || fail "release-number.yml has a concurrency group, so GitHub could cancel an assignment"
[ "$(yq -r '.jobs | keys | join(" ")' "$numbering")" = assign ] || fail "release-number.yml runs other jobs than assign"
# Three rapid pushes: GitHub's queue for their shared group runs the first, keeps the second pending and cancels it when
# the third arrives, then runs the third. So CI's runs, and their GPU, VM and completion jobs, never overlap.
running="" pending="" ci_runs=() cancelled=()
for at in 1 2 3; do
  [ "$(evaluate "$group" "$(push_event working "$(printf '%040x' "$at")" "$at")")" = "${groups[1]}" ] || fail "push $at left the queue"
  if [ -z "$running" ]; then running=$at; else [ -z "$pending" ] || cancelled+=("$pending"); pending=$at; fi
done
ci_runs=("$running" "$pending")
[ "${ci_runs[*]}" = "1 3" ] && [ "${cancelled[*]}" = 2 ] || fail "the queue model: ran ${ci_runs[*]}, cancelled ${cancelled[*]}"
# Every push's assign runs, newest first here; each waits for its predecessor, and all three take their numbers in merge
# order, the dropped second one included. The CI runs that ran read their numbers back.
start=$(git -C "$repo" rev-parse working)
new_registry '{"0.2": 60}' "$start"
x1=$(integrate x1); x2=$(integrate x2); x3=$(integrate x3); tip=$(git -C "$repo" rev-parse working)
refused "the newest push before the others" 75 assign "$x3" "$tip" 23 1
refused "the middle push before the first" 75 assign "$x2" "$tip" 22 1
[ "$(value height "$(assign "$x1" "$tip" 21 1)")" = 60 ] && [ "$(value height "$(assign "$x2" "$tip" 22 1)")" = 61 ] \
  && [ "$(value height "$(assign "$x3" "$tip" 23 1)")" = 62 ] || fail "the three pushes were not assigned 60, 61, 62 in merge order"
[ "$(count)" = 3 ] || fail "the three pushes left $(count) records"
[ "$(value height "$(lookup "$x1")")" = 60 ] && [ "$(value height "$(lookup "$x3")")" = 62 ] \
  || fail "the CI runs that ran do not read their pushes' numbers"
ok "three rapid working pushes: CI ran ${ci_runs[*]} one at a time (2 dropped), and all three were assigned 60, 61, 62 in merge order"

# The App's secrets are read only in the environment release-versions, whose deployment branch rule allows only working:
# every job of every workflow that names them runs there. The back-merge's dry proof runs only when dispatched on working
# (its job's if, evaluated as GitHub evaluates it); its workflow_run jobs run on the default branch, working.
app_jobs=0
for workflow in "$here"/../.github/workflows/*.yml; do
  while IFS=$'\t' read -r job environment; do
    [ "$environment" = release-versions ] || fail "$(basename "$workflow") job $job reads the App's secrets outside the release-versions environment"
    app_jobs=$((app_jobs + 1))
  done < <(yq -o=json '.' "$workflow" | jq -r '(.jobs // {}) | to_entries[] | select(.value | tostring | test("secrets\\.DENICE_BACKMERGE_APP_"))
    | [.key, (.value.environment | if type == "object" then .name else . end // "")] | @tsv')
done
[ "$app_jobs" -ge 2 ] || fail "only $app_jobs jobs read the App's secrets: the check found neither the back-merge nor the assign job"
backmerge_if="\${{ $(yq -r '.jobs.backmerge.if' "$here/../.github/workflows/backmerge.yml") }}"
dispatch() { printf '{"repository": "denice-aios/denice", "event_name": "workflow_dispatch", "ref": "refs/heads/%s"}' "$1"; }
[ "$(evaluate "$backmerge_if" "$(dispatch working)")" = true ] || fail "the back-merge's dry proof does not run when dispatched on working"
for ref in fast dev main feature; do
  [ "$(evaluate "$backmerge_if" "$(dispatch "$ref")")" = false ] || fail "the back-merge's dry proof runs when dispatched on $ref"
done
completed='{"repository": "denice-aios/denice", "event_name": "workflow_run", "ref": "refs/heads/working", "event": {"workflow_run": {"event": "push", "conclusion": "success", "head_branch": "dev"}}}'
[ "$(evaluate "$backmerge_if" "$completed")" = true ] || fail "the back-merge does not run after CI passes on a push"
ok "the $app_jobs jobs that read the App's secrets run in release-versions; the dry proof runs only when dispatched on working"

# The 9999 boundary: 9999 is the last number of a series; the next integration is refused and nothing is written.
start=$(git -C "$repo" rev-parse working)
new_registry '{"0.2": 9999}' "$start"
last=$(integrate last); over=$(integrate over); tip=$(git -C "$repo" rev-parse working)
out=$(assign "$last" "$tip" 81 1)
[ "$(value height "$out")" = 9999 ] || fail "the last number: $out"
refused "the number after 9999" 1 assign "$over" "$tip" 82 1
grep -q "has reached 10000" "$work/err" || fail "the limit was not named: $(cat "$work/err")"
[ "$(count)" = 1 ] || fail "the refused integration left a record"
ok "9999 is the last number of a series; the next integration is refused without writing"

# Urgent fixes (#319), on a product repository of their own whose chain is working -> fast -> dev -> main, each branch
# published as the checkouts see it (origin/<branch>). An urgent fix merged straight into main takes the next number of
# its series from the same counter as working's integrations, racing one; its back-merges down to dev, fast and working
# carry that number and write nothing on dev and fast (on working one synced record, so the next integration has a
# predecessor), deliver nothing, and never change version.props; the next integration takes the next number and its
# promotion is a promotion as before; working advances the minor; versions compare as numbers across series.
repo="$work/urgent"
git init -q -b working "$repo"; identity "$repo"
# The workflow steps' inputs placed in the checkout (the product, and the evidence stand-in below) are never committed.
printf '%s\n' eng/release-versions-import.json eng/work/ >> "$repo/.git/info/exclude"
props 0.9
tools_into "$repo"
commit start > /dev/null
base=$(git -C "$repo" rev-parse HEAD)
for branch in fast dev main; do git -C "$repo" branch "$branch"; done
publish() { local branch; for branch in working fast dev main; do git -C "$repo" update-ref "refs/remotes/origin/$branch" "$(git -C "$repo" rev-parse "$branch")"; done; }
# merge_into <branch> <commit> <subject>: the merge the queue makes (the branch's tip first, the change second).
merge_into() {
  git -C "$repo" switch -q "$1"; git -C "$repo" merge -q --no-ff -m "$3" "$2"
  git -C "$repo" rev-parse HEAD; git -C "$repo" switch -q working
}
# fix_branch <name> <from>: a change made on no protected branch, from the given commit.
fix_branch() { git -C "$repo" switch -q -c "$1" "$2"; commit "$1-change" > /dev/null; git -C "$repo" switch -q working; }
# back_merge <lower> <upper commit>: eng/backmerge.sh's own merge commit (the lower tip first, the upper commit second).
back_merge() {
  local made
  made=$(cd "$repo" && bash "$here/backmerge.sh" merge "$(git rev-parse "$1")" "$2")
  [ "$(value state "$made")" = merged ] || fail "the back-merge into $1: $made"
  value commit "$made"
}
for_urgent() { (cd "$repo" && "$script" "$1" "$registry" "$product" "${@:2}"); }
# record_at <path>: a record as the registry holds it: its file while one is there (a migration keeps the files it
# read), else its one entry in versions.json.
record_at() {
  git -C "$registry" show "release-versions:$1" 2> /dev/null \
    || git -C "$registry" show release-versions:versions.json 2> /dev/null | jq -e --arg p "$1" \
      '[.entries[] | select(.path == $p)] | if length == 1 then .[0].record else error("no single entry for " + $p) end'
}
cp "$here/release-versions-import.json" "$repo/eng/"   # the product, for the workflow steps; never committed
new_registry '{"0.9": 49}' "$base"
w1=$(integrate w1); publish
[ "$(value height "$(assign "$w1" refs/remotes/origin/working 101 1)")" = 49 ] || fail "w1 did not take 49"
fast1=$(merge_into fast "$w1" "Merge pull request #2 from x"); dev1=$(merge_into dev "$fast1" "Merge pull request #3 from x")
main1=$(merge_into main "$dev1" "Merge pull request #4 from x")
git -C "$repo" tag 0.9.49-internal "$fast1"; git -C "$repo" tag 0.9.49-pre-release "$dev1"; git -C "$repo" tag 0.9.49 "$main1"

# The race: the urgent fix and working's next integration write at the same moment; working's lands first, the fix's
# writer reads again and appends after it. One counter: 50 and 51, in write order, never the same number.
fix_branch fix1 main
urgent=$(merge_into main fix1 "Merge pull request #5 from x")
w2=$(integrate w2); publish
[ "$(cd "$repo" && "$script" classify "$urgent" main "$main1")" = urgent-fix ] || fail "the urgent fix is not shaped as one"
rm -f "$work/before-push.done"
echo "cd '$repo' && '$script' assign '$registry' $product $w2 refs/remotes/origin/working 102 1" > "$work/before-push"
out=$(for_urgent emergency "$urgent" refs/remotes/origin/main 103 1)
[ -f "$work/before-push.done" ] || fail "working's integration did not race the urgent fix"
[ "$(value height "$out")" = 51 ] && [ "$(value commit "$out")" = "$urgent" ] || fail "the urgent fix: $out"
[ "$(record_at assignments/0.9/50.json | jq -r '.commit + " " + (.kind // "-")')" = "$w2 -" ] \
  && [ "$(record_at assignments/0.9/51.json | jq -c '[.commit, .kind, .branch]')" = "[\"$urgent\",\"emergency\",\"main\"]" ] \
  || fail "the race did not leave 50 for working and 51 for the urgent fix"
before=$(head_of)
[ "$(value height "$(for_urgent emergency "$urgent" refs/remotes/origin/main 103 2)")" = 51 ] && [ "$(head_of)" = "$before" ] \
  || fail "a retry of the urgent fix wrote again"
[ "$(value height "$(lookup "$urgent" main)")" = 51 ] || fail "the urgent fix's record is not found on main"
refused "a working lookup of the urgent fix" 1 lookup "$urgent"
out=$(for_urgent verify "$urgent" main "$main1")
[ "$(value kind "$out")" = urgent-fix ] && [ "$(value height "$out")" = 51 ] && [ "$(value hash "$out")" = "${urgent:0:7}" ] \
  || fail "main's version job: $out"
# The action: the push to main finds the pull request's temporary number and replaces it with the record's; the pull
# request's own runs build under their own identity with no number yet, never touching the registry.
astep() { # astep <event> <ref> <destination> <commit> <version file> <before> <group base> [registry]
  : > "$work/runner/output"; : > "$work/summary"
  (cd "$repo" && env -u BASH_ENV REGISTRY="${8:-$registry}" PRODUCT="$product" VERSION_FILE="$5" COMMIT="$4" RELEASE="" EVENT="$1" \
    GITHUB_REF="$2" DENICE_RELEASE_BRANCH="$3" BEFORE="$6" MERGE_GROUP_BASE="$7" GITHUB_SHA="$4" GITHUB_RUN_ID=7002 \
    GITHUB_RUN_ATTEMPT=1 RUNNER_TEMP="$work/runner" GITHUB_STEP_SUMMARY="$work/summary" GITHUB_OUTPUT="$work/runner/output" \
    bash -e "$work/step.sh")
}
echo '{"major_minor":"0.9","height":3,"hash":"'"${urgent:0:7}"'"}' > "$work/urgent.json"
astep push refs/heads/main main "$urgent" "$work/urgent.json" "$main1" "" > /dev/null || fail "the action refused the urgent fix's push"
[ "$(jq -c . "$work/urgent.json")" = "{\"major_minor\":\"0.9\",\"height\":51,\"hash\":\"${urgent:0:7}\"}" ] \
  && ! grep -q '^synced=' "$work/runner/output" || fail "the urgent fix's push built $(cat "$work/urgent.json")"
fix_head=$(git -C "$repo" rev-parse fix1)
rm -f "$work/urgent-pr.json"
astep pull_request refs/pull/5/merge main "$fix_head" "$work/urgent-pr.json" "" "" "$work/no-registry.git" > /dev/null \
  || fail "the urgent fix's pull request run failed"
grep -qx urgent=true "$work/runner/output" && [ ! -e "$work/urgent-pr.json" ] || fail "the pull request run: $(cat "$work/runner/output")"
compute_urgent() { (cd "$repo" && env -u CI GITHUB_OUTPUT='' CHANNEL=pr-5 FILE="$work/urgent-pr.json" NUMBER_COMMIT="$fix_head" RELEASE="" \
  DENICE_RELEASE_BRANCH=main VERIFIED="" URGENT="$1" GITHUB_RUN_ID=7002 GITHUB_RUN_ATTEMPT=1 TESTED_COMMIT="$urgent" bash -e "$work/compute.sh"); }
out=$(compute_urgent true) || fail "the urgent fix's pull request was not built"
[[ $(value tag "$out") == 0.9.*-pr-5.7002.1 ]] || fail "the urgent fix's pull request build: $out"
rm -f "$work/urgent-pr.json"
if compute_urgent "" > /dev/null 2>&1; then fail "a pull request into main that is no urgent fix computed a number"; fi
ok "an urgent fix racing working's integration: 50 and 51 from one counter in write order, kept on retry, read by main's version job"

# Back-merges main -> dev -> fast -> working, each through its pull request merged by the queue: every level carries 51,
# writes nothing on dev and fast, ships nothing, and on working writes one synced record and no number.
before=$(head_of)
b1=$(back_merge dev "$urgent"); q1=$(merge_into dev "$b1" "Merge pull request #8 from x"); publish
out=$(for_urgent carry "$q1" dev "$dev1")
[ "$(value height "$out")" = 51 ] && [ "$(value commit "$out")" = "$urgent" ] && [ "$(value synced "$out")" = "$q1" ] \
  && [ "$(value hash "$out")" = "${q1:0:7}" ] || fail "dev's synchronization: $out"
[ "$(value height "$(for_urgent carry "$b1" dev -)")" = 51 ] || fail "the back-merge pull request's head does not carry 51"
[ "$(value kind "$(for_urgent verify "$q1" dev "$dev1")")" = sync ] || fail "dev's push is not verified as a synchronization"
rm -f "$work/sync.json"
astep push refs/heads/dev dev "$q1" "$work/sync.json" "$dev1" "" > /dev/null || fail "the action refused dev's synchronization"
grep -qx synced=true "$work/runner/output" && [ "$(jq -r .height "$work/sync.json")" = 51 ] || fail "dev's synchronization in the action"
b2=$(back_merge fast "$q1"); q2=$(merge_into fast "$b2" "Merge pull request #9 from x"); publish
[ "$(value height "$(for_urgent carry "$q2" fast "$fast1")")" = 51 ] || fail "fast's synchronization does not carry 51"
[ "$(head_of)" = "$before" ] || fail "a synchronization on dev or fast wrote to the registry"
b3=$(back_merge working "$q2"); q3=$(merge_into working "$b3" "Merge pull request #10 from x"); publish
records=$(count)
out=$(assign "$q3" refs/remotes/origin/working 104 1)
[ "$(value height "$out")" = 51 ] && [ "$(value synced "$out")" = "$q3" ] && [ "$(count)" = "$records" ] || fail "working's synchronization: $out"
[ "$(record_at "synced/$q3.json" | jq -c '[.record, .tree == .original_tree]')" = '["assignments/0.9/51.json",false]' ] \
  && [ "$(record_at "synced/$q3.json" | jq -r .original_tree)" = "$(git -C "$repo" rev-parse "$urgent^{tree}")" ] \
  || fail "the synced record does not name its own tree and the urgent fix's: $(record_at "synced/$q3.json")"
[ "$(value height "$(lookup "$q3")")" = 51 ] || fail "working's version job does not read the synchronization"
# No second delivery: no tag on any synchronization, ci.yml ships nothing for one, and a release tag naming one is refused.
for synced in "$q1" "$q2" "$q3" "$b1" "$b2" "$b3"; do
  [ -z "$(git -C "$repo" tag --points-at "$synced")" ] || fail "a synchronization has a tag"
  git -C "$repo" diff --quiet "$synced^1" "$synced" -- eng/version.props || fail "a synchronization changed eng/version.props"
done
refused "a release tag naming dev's synchronization" 1 for_urgent verify "$q1" dev "$dev1" 0.9.51-pre-release
ship=$(yq -r '.jobs.version.outputs.ship' "$ci")
steps_of() { printf '{"steps": {"ship": {"outputs": {"ship": "true"}}, "id": {"outputs": {"synced": "%s"}}}}' "$1"; }
[ "$(evaluate "$ship" '{}' "$(steps_of true)")" = false ] && [ "$(evaluate "$ship" '{}' "$(steps_of '')")" = true ] \
  || fail "ci.yml ships a synchronization, or no longer ships anything else"
# The version job's real ship step, run for a push, with the job's output read from it (synced left empty, so the job's
# answer is the step's): a working push never ships, a synchronization (q3) or an ordinary integration (w2) alike; a
# promotion pushed to fast (fast1) ships. On a copy of ci.yml without working's guard, the working push ships, so this
# check fails if the guard is removed.
ship_of() { # ship_of <workflow file> <branch> <commit>: '<step ship>/<job ship>' for a push of <commit> to <branch>
  local file=$1 step
  evaluate "$(yq -r '.jobs.version.steps[] | select(.id == "ship") | .run' "$file")" \
    "$(printf '{"event_name": "push", "ref": "refs/heads/%s"}' "$2")" > "$work/ship.sh"
  : > "$work/ship.out"
  (cd "$repo" && env -u BASH_ENV BEFORE="$(git rev-parse "$3^1")" GITHUB_SHA="$3" GITHUB_EVENT_NAME=push \
    GITHUB_OUTPUT="$work/ship.out" bash -e "$work/ship.sh") > /dev/null || fail "the ship step failed for a push of $3 to $2"
  step=$(sed -n 's/^ship=//p' "$work/ship.out")
  echo "$step/$(evaluate "$(yq -r '.jobs.version.outputs.ship' "$file")" '{}' \
    "$(printf '{"steps": {"ship": {"outputs": {"ship": "%s"}}, "id": {"outputs": {"synced": ""}}}}' "$step")")"
}
[ "$(ship_of "$ci" working "$q3")" = false/false ] || fail "a working push of the synchronization ships: $(ship_of "$ci" working "$q3")"
[ "$(ship_of "$ci" working "$w2")" = false/false ] || fail "a working push of an ordinary integration ships: $(ship_of "$ci" working "$w2")"
[ "$(ship_of "$ci" fast "$fast1")" = true/true ] || fail "the control, a promotion pushed to fast, does not ship: $(ship_of "$ci" fast "$fast1")"
grep -v 'refs/heads/working ]; then ship=false; fi' "$ci" > "$work/ci-unguarded.yml"
[ "$(($(wc -l < "$ci") - $(wc -l < "$work/ci-unguarded.yml")))" = 1 ] || fail "working's ship guard is not exactly one line of ci.yml"
[ "$(ship_of "$work/ci-unguarded.yml" working "$w2")" = true/true ] \
  || fail "without working's guard a working push still does not ship, so the check cannot see the guard removed"
yq -r '.jobs.release.steps[] | select(.id == "ownership") | .run' "$ci" > "$work/ownership.sh"
mkdir -p "$work/own"
refused "publishing dev's synchronization" 1 bash -c 'cd "$1" && env -u BASH_ENV RUNNER_TEMP="$2" REGISTRY="$3" GITHUB_SHA="$4" BEFORE="$5" GITHUB_REF_NAME=dev TAG=0.9.51-pre-release DENICE_ASSET_VERSION=0.9.51-pre-release bash -e "$6"' _ "$repo" "$work/own" "$registry" "$q1" "$dev1" "$work/ownership.sh"
grep -q "a synchronization delivers nothing" "$work/err" || fail "publication refused the synchronization for another reason: $(cat "$work/err")"
ok "the urgent fix's back-merges to dev, fast and working carry 51 with no new number, no tag and no delivery"

# A synchronization never claims the urgent fix's delivery: its combined tree is not the released tree, so neither a
# promotion of it nor an urgent-fix lookup of it finds the fix's record.
refused "a promotion of dev's synchronization to main matched to the urgent fix" 1 for_urgent source "$q1" main "$q1"
refused "an urgent-fix lookup of dev's synchronization" 1 lookup "$q1" main
# An older number still pending on dev cannot reach main once the urgent fix's 51 is released there: 50 is refused as a
# downgrade and keeps its number (no renumbering); only a later valid promotion goes up.
git -C "$repo" tag 0.9.51 "$urgent"
older=$(git -C "$repo" commit-tree "$(git -C "$repo" rev-parse "$w2^{tree}")" -p "$urgent" -p "$w2" -m "Merge pull request #12 from x")
refused "promoting the pending 0.9.50 to main after 0.9.51" 1 for_urgent source "$older" main "$w2"
grep -q "would go below 0.9.51" "$work/err" || fail "the pending 0.9.50 was refused for another reason: $(cat "$work/err")"
[ "$(record_at assignments/0.9/50.json | jq -r .commit)" = "$w2" ] || fail "the refused promotion renumbered 50"
git -C "$repo" tag -d 0.9.51 > /dev/null
ok "a synchronization cannot claim the urgent fix's record, and an older number pending on dev is refused below it, not renumbered"

# The next integration takes the next number from the same counter, after the synchronization; its promotion is verified
# as a promotion, never matched to the urgent fix's record, and fast's next release still lists the fix: it lies between
# fast's previous release and the promoted commit, the range a release record reads.
w3=$(integrate w3); publish
[ "$(value height "$(assign "$w3" refs/remotes/origin/working 105 1)")" = 52 ] || fail "the integration after the synchronization"
fast3=$(merge_into fast "$w3" "Merge pull request #11 from x"); publish
out=$(for_urgent verify "$fast3" fast "$q2")
[ "$(value kind "$out")" = promotion ] && [ "$(value height "$out")" = 52 ] && [ "$(value commit "$out")" = "$w3" ] \
  || fail "the promotion after the synchronization: $out"
git -C "$repo" rev-list 0.9.49-internal.."$fast3" | grep -qx "$urgent" || fail "fast's next release would not list the urgent fix"
git -C "$repo" tag 0.9.52-internal "$fast3"
ok "the next integration takes 52 from the same counter and its promotion to fast is a promotion that lists the fix"

# Working advances the minor: a new series. Versions compare as numbers: 0.10.0 follows 0.9.52, which text order would
# get wrong; and a lower version is refused on a destination that has a higher one in any series.
git -C "$repo" switch -q -c minor working; props 0.10; record_for minor > /dev/null; git -C "$repo" add -A; git -C "$repo" commit -q -m minor
git -C "$repo" switch -q working; git -C "$repo" merge -q --no-ff -m "merge minor" minor
w4=$(git -C "$repo" rev-parse HEAD); publish
out=$(assign "$w4" refs/remotes/origin/working 106 1)
[ "$(value major_minor "$out")" = 0.10 ] && [ "$(value height "$out")" = 0 ] || fail "the new series: $out"
fast4=$(merge_into fast "$w4" "Merge pull request #12 from x"); publish
[ "$(value height "$(for_urgent verify "$fast4" fast "$fast3")")" = 0 ] || fail "0.10.0 after 0.9.52-internal was refused"
[ "$(printf '0.9.52\n0.10.0\n' | sort | tail -1)" = 0.9.52 ] || fail "text order no longer gets it wrong: the example proves nothing"
git -C "$repo" tag 0.10.0-internal "$q2"
refused "0.9.52 after 0.10.0 on fast" 1 for_urgent verify "$fast3" fast "$q2"
git -C "$repo" tag -d 0.10.0-internal > /dev/null; git -C "$repo" tag 0.9.53-internal "$q2"
refused "0.9.52 after 0.9.53 on fast, with an urgent fix's record in the registry" 1 for_urgent verify "$fast3" fast "$q2"
grep -q "would go below 0.9.53" "$work/err" || fail "the downgrade was not named: $(cat "$work/err")"
git -C "$repo" tag -d 0.9.53-internal > /dev/null
ok "working advances to 0.10, which follows 0.9.52 as a number, and a lower version is refused on its destination"

# The trusted job (release-number.yml, its workflow_run step), run as the workflow runs it from working's checkout, with
# GitHub's evidence (eng/work/validate.py arrival, tested with a fake API in eng/work/test_validate.py) answered by a
# stand-in that logs its arguments: a verified promotion writes a receipt and a synchronization writes nothing; a promotion
# that fails source, and an urgent fix without its proof, are red and write nothing; a verified urgent fix on main takes
# the next number of main's series (0.9: 53, from the same counter, though working is on 0.10).
yq -r '.jobs.assign.steps[] | select(.name | test("^Verify the push")) | .run' "$numbering" > "$work/trusted.sh"
[ -s "$work/trusted.sh" ] || fail "release-number.yml has no step verifying pushes to main, dev and fast"
# evidence_stand_in: eng/work/validate.py in $repo, standing in for GitHub's evidence when run as the workflow step's
# command: it logs its arguments to $ARRIVAL_LOG and exits with $ARRIVAL. Imported (the script's record reader), it is
# this checkout's own validate.py (validate_shim).
evidence_stand_in() {
  validate_shim "$repo" "$(printf '%s\n' 'if __name__ == "__main__":' '    import os, sys' \
    '    open(os.environ["ARRIVAL_LOG"], "a").write(" ".join(sys.argv[1:]) + "\n")' '    sys.exit(int(os.environ["ARRIVAL"]))')"
}
evidence_stand_in
trusted() { # trusted <branch> <commit> <evidence exit code>
  : > "$work/arrival.log"; : > "$work/summary"
  (cd "$repo" && env -u BASH_ENV GH_TOKEN=read APP_TOKEN=write REGISTRY="$registry" SHA="$2" BRANCH="$1" ARRIVAL="$3" \
    ARRIVAL_LOG="$work/arrival.log" GITHUB_SHA="$(git rev-parse HEAD)" GITHUB_REF=refs/heads/working GITHUB_RUN_ID=7003 \
    GITHUB_RUN_ATTEMPT=1 RUNNER_TEMP="$work/runner" GITHUB_STEP_SUMMARY="$work/summary" bash -e "$work/trusted.sh")
}
out=$(trusted fast "$fast4" 0) || fail "a verified promotion turned the trusted job red"
grep -qx -- "arrival --branch fast --sha $fast4 --kind promotion --landed" "$work/arrival.log" \
  && grep -q "is a promotion of 0.10.0: it takes no number here" <<< "$out" || fail "the promotion: $out $(cat "$work/arrival.log")"
record_at "promotions/fast/$fast4.json" | jq -e --arg sha "$fast4" --arg source "$w4" \
  '.commit == $sha and .integration == $source and .branch == "fast" and .run == "7003" and .attempt == "1"' > /dev/null \
  || fail "the promotion did not record its merge and original assignment"
receipt_tip=$(head_of)
trusted fast "$fast4" 0 > /dev/null || fail "retrying the promotion"
[ "$(head_of)" = "$receipt_tip" ] || fail "a retry changed the registry"
out=$(trusted dev "$q1" 0) || fail "a synchronization turned the trusted job red"
grep -q -- "--kind sync" "$work/arrival.log" && grep -q "is a sync of 0.9.51: it takes no number here" <<< "$out" \
  || fail "the synchronization's no-op: $out"
git -C "$repo" switch -q fast; commit fast-only > /dev/null; git -C "$repo" switch -q working
fast_only=$(git -C "$repo" rev-parse fast); publish
refused "a promotion-looking push that source refuses" 1 trusted fast "$fast_only" 0
refused "a promotion GitHub does not show" 1 trusted fast "$fast4" 1
fix_branch fix2 main
urgent2=$(merge_into main fix2 "Merge pull request #13 from x"); publish
refused "an urgent fix without its proof" 1 trusted main "$urgent2" 1
grep -q -- "--kind urgent-fix" "$work/arrival.log" || fail "the urgent fix was not checked as one: $(cat "$work/arrival.log")"
trusted main "$urgent2" 0 > /dev/null || fail "a verified urgent fix was not numbered"
[ "$(record_at assignments/0.9/53.json | jq -c '[.commit, .kind]')" = "[\"$urgent2\",\"emergency\"]" ] \
  || fail "the urgent fix after the minor advance did not take 0.9.53"
ok "the trusted job: only promotions have receipts, no allocation for a synchronization, a verified urgent fix takes 0.9.53, anything unproven fails"

# A promotion that fails source fails for every reason, with urgent fixes' records in the registry, and never waits for
# or becomes an emergency: another source branch, more than one carrying integration, a changed record, an unreachable
# registry. An urgent fix's shape with no record waits (75), and a bare push to main fails as a promotion.
git -C "$repo" update-ref refs/remotes/origin/working "$w1"
refused "a promotion whose integration is not on its source branch" 1 for_urgent verify "$fast3" fast "$q2"
publish
x5=$(integrate x5); publish
assign "$x5" refs/remotes/origin/working 107 1 > /dev/null
# Two assignments carrying one tree: every integration the writer numbers adds its own change record, so two of them
# never share a tree; two integrations made before identifiers can (an empty change merged after another). Imported,
# a promotion of that tree is refused as carried by both.
urgent_repo=$repo urgent_registry=$registry
repo="$work/two-carriers"; git init -q -b working "$repo"; identity "$repo"
props 0.2; tools_into "$repo"; commit two-carriers-start > /dev/null
t1=$(integrate_legacy t1)
git -C "$repo" switch -q -c same working; git -C "$repo" commit -q --allow-empty -m same; git -C "$repo" switch -q working
git -C "$repo" merge -q --no-ff -m "merge same" same; same=$(git -C "$repo" rev-parse HEAD)
[ "$(git -C "$repo" rev-parse "$same^{tree}")" = "$(git -C "$repo" rev-parse "$t1^{tree}")" ] || fail "the empty change changed the tree"
registry="$work/two-carriers-registry.git"; git init -q --bare -b release-versions "$registry"
BASE=$same import_file "$work/two-carriers-import.json" "49:$t1:601" "50:$same:602"
jq '.series = {"0.2": 51}' "$work/two-carriers-import.json" > "$work/two-carriers-import.next" \
  && mv "$work/two-carriers-import.next" "$work/two-carriers-import.json"
import_into "$work/two-carriers-import.json" > /dev/null || fail "the import of two integrations with one tree"
carried=$(git -C "$repo" commit-tree -p "$(git -C "$repo" rev-parse "$t1^1")" -p "$same" -m "promote the shared tree" "$same^{tree}")
refused "a promotion carried by two integrations" 1 source_of "$carried" fast "$same"
grep -q "more than one assignment carries" "$work/err" || fail "two carriers were not named: $(cat "$work/err")"
repo=$urgent_repo registry=$urgent_registry
snapshot=$(head_of)
editor; jq '.run = "1"' "$edit/assignments/0.9/52.json" > "$edit/x" && mv "$edit/x" "$edit/assignments/0.9/52.json"
git -C "$edit" commit -q -am "change 52"; git -C "$edit" push -q origin release-versions
refused "a promotion read from a changed registry" 1 for_urgent verify "$fast3" fast "$q2"
git -C "$registry" update-ref refs/heads/release-versions "$snapshot"
refused "a promotion with no registry" 1 bash -c 'cd "$1" && "$2" verify "$3" "$4" "$5" fast "$6"' _ "$repo" "$script" "$work/no-registry.git" "$product" "$fast3" "$q2"
git -C "$repo" switch -q -c fix3 main; props 0.11; git -C "$repo" add -A; git -C "$repo" commit -q -m "0.11 on main"
git -C "$repo" switch -q working
urgent3=$(merge_into main fix3 "Merge pull request #15 from x"); publish
refused "an urgent fix that changes eng/version.props" 1 for_urgent emergency "$urgent3" refs/remotes/origin/main 109 1
grep -q "only an integration into working starts a new series" "$work/err" || fail "the series rule was not named: $(cat "$work/err")"
refused "an urgent fix's shape with no record" 75 for_urgent verify "$urgent3" main "$urgent2"
refused "an urgent fix's lookup on main with no record yet" 75 lookup "$urgent3" main
git -C "$repo" switch -q main; commit bare-push > /dev/null; git -C "$repo" switch -q working
bare=$(git -C "$repo" rev-parse main); publish
refused "an urgent fix that is no longer main's tip" 1 for_urgent emergency "$urgent3" refs/remotes/origin/main 109 1
refused "a bare push to main" 1 for_urgent verify "$bare" main "$urgent3"
ok "a promotion failing source fails for each reason with urgent fixes recorded; unrecorded and series-changing fixes are refused"

# Back-merge refusals: the wrong previous tip, a merge holding more than git's merge of its parents, and a commit from
# main with no emergency record. On working such a back-merge is an ordinary integration with the next number.
refused "dev's synchronization from another previous tip" 1 for_urgent carry "$q1" dev "$main1"
git -C "$repo" switch -q --detach "$b1"; echo more > "$repo/more.txt"; git -C "$repo" add more.txt
more_tree=$(git -C "$repo" write-tree); git -C "$repo" reset -q --hard; git -C "$repo" switch -q working
more=$(git -C "$repo" commit-tree "$more_tree" -p "$dev1" -p "$urgent" -m "a back-merge with a change of its own")
refused "a back-merge holding more than the merge" 1 for_urgent carry "$more" dev -
unrecorded=$(back_merge dev "$bare")
refused "a back-merge of a main commit with no emergency record" 1 for_urgent carry "$unrecorded" dev -
grep -q "has no emergency record" "$work/err" || fail "the missing record was not named: $(cat "$work/err")"
git -C "$repo" switch -q -c ordinary "$(back_merge working "$fast_only")"; record_for ordinary > /dev/null
git -C "$repo" add -A; git -C "$repo" commit -q -m "the ordinary back-merge's change record"; git -C "$repo" switch -q working
ordinary=$(merge_into working ordinary "Merge pull request #16 from x"); publish
out=$(assign "$ordinary" refs/remotes/origin/working 110 1)
[ "$(value major_minor "$out")" = 0.10 ] && [ -z "$(value synced "$out")" ] || fail "an ordinary back-merge into working: $out"
ok "a back-merge from another tip, with more than the merge, or of an unrecorded commit carries nothing; on working it is numbered"

# The trusted job's workflow: its trigger and condition, evaluated as GitHub evaluates them, and its checkout: working's.
[ "$(yq -r '.on.workflow_run.types | join(" ")' "$numbering")" = requested ] \
  && [ "$(yq -r '.on.workflow_run.branches | join(" ")' "$numbering")" = "main dev fast" ] \
  && [ "$(yq -r '.on.workflow_run.workflows | join(" ")' "$numbering")" = CI ] || fail "release-number.yml's workflow_run trigger"
assign_if="\${{ $(yq -r '.jobs.assign.if' "$numbering") }}"
ci_run() { printf '{"repository": "o/r", "event_name": "workflow_run", "ref": "refs/heads/working", "event": {"workflow_run": {"event": "%s", "head_branch": "%s", "path": "%s", "head_repository": {"full_name": "%s"}}}}' "$@"; }
[ "$(evaluate "$assign_if" "$(ci_run push main .github/workflows/ci.yml o/r)")" = true ] || fail "CI's push run on main does not start the trusted job"
[ "$(evaluate "$assign_if" '{"event_name": "push", "ref_protected": true}')" = true ] || fail "a protected working push does not assign"
for case in "pull_request main .github/workflows/ci.yml o/r" "push main .github/workflows/ci.yml fork/r" \
  "push main .github/workflows/other.yml o/r" "push working .github/workflows/ci.yml o/r" "push feature .github/workflows/ci.yml o/r"; do
  # shellcheck disable=SC2086 # the case's four fields
  [ "$(evaluate "$assign_if" "$(ci_run $case)")" = false ] || fail "the trusted job runs for: $case"
done
[ "$(yq -r '[.jobs.assign.steps[] | select(.uses // "" | test("actions/checkout")) | .with.ref // ""] | join("")' "$numbering")" = "" ] \
  && ! yq -r '.jobs.assign.steps[] | .with // {} | tostring' "$numbering" | grep -q 'workflow_run' \
  || fail "the trusted job checks out or passes the pushed commit to an action"
ok "the trusted job starts only for CI's own push runs on main, dev and fast in this repository, from working's checkout"

# One history file (#319): the registry above, holding assignments in two series, two urgent fixes, a synchronization
# and a promotion receipt as files, migrated once to versions.json. Every reader's answer, receipts included, is the same
# after the migration; a second migration changes nothing; every later record is an entry appended to versions.json, never
# a file, with the registry commit that first held it as its receipt; and a copy whose history changes, removes or
# reorders an entry, rewrites a receipt or start, adds a record file after the migration or drops versions.json is
# refused by every reader.
answers() { # every kind of answer the registry gives, receipts included
  local c
  for c in "$w1" "$w2" "$w3" "$w4"; do lookup "$c"; done
  lookup "$urgent" main; lookup "$urgent2" main; lookup "$q3"
  for_urgent carry "$q1" dev "$dev1"
  for_urgent verify "$fast4" fast "$fast3"
}
migrate() { (cd "$repo" && "$script" migrate "$registry" "$product"); }
versions() { git -C "$registry" show "release-versions:versions.json"; }
before_answers=$(answers)
legacy_tip=$(head_of)
legacy_files=$(git -C "$registry" ls-tree -r --name-only release-versions -- assignments synced promotions)
[ -n "$(grep '^synced/' <<< "$legacy_files")" ] && [ -n "$(grep '^promotions/' <<< "$legacy_files")" ] \
  && [ "$(jq -r '.kind // empty' <(record_at assignments/0.9/51.json))" = emergency ] || fail "the registry lacks a kind of record to migrate"
out=$(migrate)
migration=$(head_of)
[ "$(value registry "$out")" = "$migration" ] && [ "$(git -C "$registry" rev-parse "$migration^")" = "$legacy_tip" ] \
  && [ "$(git -C "$registry" diff --name-status "$legacy_tip" "$migration")" = "$(printf 'A\tversions.json')" ] \
  || fail "the migration is not one commit adding only versions.json on the registry it read: $out"
[ "$(value migrated "$out")" = "$(wc -l <<< "$legacy_files" | tr -d ' ')" ] && [ "$(versions | jq -r .migrated_from)" = "$legacy_tip" ] \
  && [ "$(versions | jq -c .start)" = "$(record_at start.json | jq -c .)" ] || fail "versions.json does not hold every record and start: $out"
# Checked in the migration commit's own revision of versions.json: it alone holds the whole history before it.
at_migration=$(git -C "$registry" show "$migration:versions.json")
[ "$(jq '.entries | length' <<< "$at_migration")" = "$(wc -l <<< "$legacy_files" | tr -d ' ')" ] \
  && [ "$(jq -c .start <<< "$at_migration")" = "$(git -C "$registry" show "$legacy_tip:start.json" | jq -c .)" ] \
  || fail "the migration commit's versions.json does not hold exactly the records and start before it"
while IFS= read -r path; do
  jq -e --arg p "$path" --argjson r "$(git -C "$registry" show "$legacy_tip:$path")" \
    --arg a "$(git -C "$registry" log --format=%H --diff-filter=A "$legacy_tip" -- "$path")" \
    'any(.entries[]; .path == $p and .record == $r and .registry == $a)' <<< "$at_migration" > /dev/null \
    || fail "the migration commit's versions.json does not keep $path exactly, with the registry commit that added it"
done <<< "$legacy_files"
[ "$(answers)" = "$before_answers" ] || fail "an answer changed with the migration: $(diff <(echo "$before_answers") <(answers))"
out=$(migrate)
[ "$(value migrated "$out")" = unchanged ] && [ "$(value registry "$out")" = "$migration" ] && [ "$(head_of)" = "$migration" ] \
  || fail "a second migration: $out"
ok "the migration keeps every record, receipt, start and answer in one versions.json, once, beside the files it read"

# After it, a write appends an entry to the same file and adds no file; a retry, a lookup and the next entries keep
# the first receipt; a promotion's receipt is an entry too.
w5=$(integrate w5); publish
entries=$(versions | jq '.entries | length')
# The 0.10 history the sections above left: w4, x5 and ordinary took 0, 1 and 2 in that order, with no gap, both in the
# record files and in versions.json; so the next number is 3.
[ "$(git -C "$registry" ls-tree --name-only release-versions assignments/0.10/ | LC_ALL=C sort | tr '\n' ' ')" \
    = "assignments/0.10/0.json assignments/0.10/1.json assignments/0.10/2.json " ] \
  && [ "$(for n in 0 1 2; do record_at "assignments/0.10/$n.json" | jq -r .commit; done | tr '\n' ' ')" = "$w4 $x5 $ordinary " ] \
  || fail "the record files of 0.10 are not w4, x5 and ordinary at 0 to 2"
[ "$(versions | jq -c '[.entries[] | select(.path | startswith("assignments/0.10/")) | [.path, .record.commit, .record.patch]]')" \
    = "$(jq -nc --arg a "$w4" --arg b "$x5" --arg c "$ordinary" '[["assignments/0.10/0.json", $a, 0],
      ["assignments/0.10/1.json", $b, 1], ["assignments/0.10/2.json", $c, 2]]')" ] \
  || fail "versions.json does not hold 0.10's three entries in order: $(versions | jq -c '[.entries[].path]')"
next=3
out=$(assign "$w5" refs/remotes/origin/working 107 1)
w5_receipt=$(value registry "$out")
[ "$(value major_minor "$out").$(value height "$out")" = "0.10.$next" ] && [ "$w5_receipt" = "$(head_of)" ] \
  && [ "$(git -C "$registry" diff --name-status "$migration" "$w5_receipt")" = "$(printf 'M\tversions.json')" ] \
  && [ "$(versions | jq '.entries | length')" = $((entries + 1)) ] \
  && versions | jq -e --arg c "$w5" --arg p "assignments/0.10/$next.json" '.entries[-1] | .path == $p and .record.commit == $c and
       .record.run == "107" and (has("registry") | not)' > /dev/null || fail "the first assignment after the migration: $out"
fast5=$(merge_into fast "$w5" "Merge pull request #14 from x"); publish
trusted fast "$fast5" 0 > /dev/null || fail "a verified promotion after the migration turned the trusted job red"
versions | jq -e --arg sha "$fast5" --arg source "$w5" '.entries[-1] | .path == ("promotions/fast/" + $sha + ".json") and
  .record.integration == $source and .record.branch == "fast"' > /dev/null || fail "the promotion receipt is not an entry"
[ -z "$(git -C "$registry" diff --name-only "$migration" release-versions -- assignments synced promotions start.json)" ] \
  || fail "a record file was written after the migration"
before=$(head_of)
[ "$(value registry "$(assign "$w5" refs/remotes/origin/working 107 2)")" = "$w5_receipt" ] && [ "$(head_of)" = "$before" ] \
  && [ "$(value registry "$(lookup "$w5")")" = "$w5_receipt" ] && [ "$(value registry "$(lookup "$w1")")" = "$(value registry "$(head -5 <<< "$before_answers")")" ] \
  || fail "a retry or lookup after the migration gave another receipt"
ok "after the migration each record is an entry appended to versions.json, with the registry commit that first held it as its receipt"

# Concurrent writers and a lost response, after the migration: one entry per integration, in merge order.
w6=$(integrate w6); w7=$(integrate w7); publish
rm -f "$work/before-push.done"
echo "cd '$repo' && '$script' assign '$registry' $product $w6 refs/remotes/origin/working 108 9" > "$work/before-push"
out=$(assign "$w6" refs/remotes/origin/working 108 1)
[ -f "$work/before-push.done" ] && [ "$(value height "$out")" = $((next + 1)) ] \
  && [ "$(versions | jq --arg c "$w6" '[.entries[] | select(.record.commit == $c)] | length')" = 1 ] \
  && [ "$(versions | jq -r --arg c "$w6" '.entries[] | select(.record.commit == $c) | .record.attempt')" = 9 ] \
  || fail "two writers of w6 after the migration: $out"
touch "$work/lost-response"
out=$(assign "$w7" refs/remotes/origin/working 109 1)
[ -f "$work/lost-response.done" ] && [ "$(value height "$out")" = $((next + 2)) ] \
  && [ "$(versions | jq --arg c "$w7" '[.entries[] | select(.record.commit == $c)] | length')" = 1 ] \
  || fail "a lost response after the migration: $out"
ok "after the migration, a second writer and a lost response leave one entry per integration, in merge order"

# A copy of the registry with one more ordinary commit: every such history is refused by every reader.
tampered() { # tampered <what> <command run in a checkout of the copy>
  local copy saved_registry=$registry
  copy=$(mktemp -d "$work/tampered.XXXX")
  git clone -q --bare "$registry" "$copy/r.git"
  git clone -q --branch release-versions "$copy/r.git" "$copy/w"; identity "$copy/w"
  (cd "$copy/w" && bash -c "$2") || fail "cannot tamper: $1"
  git -C "$copy/w" add -A; git -C "$copy/w" commit -q -m "$1"; git -C "$copy/w" push -q origin release-versions
  registry="$copy/r.git"
  refused "$1: lookup" 1 lookup "$w1"
  refused "$1: assign" 1 assign "$w7" refs/remotes/origin/working 109 2
  refused "$1: verify" 1 for_urgent verify "$fast4" fast "$fast3"
  registry=$saved_registry
}
edit() { echo "jq '$1' versions.json > v && mv v versions.json"; }
tampered "an entry's record changed" "$(edit '.entries[0].record.tree = "'"$(printf '0%.0s' {1..40})"'"')"
tampered "an entry removed" "$(edit '.entries |= del(.[1])')"
tampered "the last entry removed" "$(edit '.entries |= .[:-1]')"
tampered "two entries reordered" "$(edit '.entries |= ([.[1], .[0]] + .[2:])')"
tampered "a migrated receipt rewritten" "$(edit '.entries[0].registry = "'"$migration"'"')"
tampered "a receipt claimed by a later entry" "$(edit '.entries[-1].registry = "'"$migration"'"')"
tampered "an entry repeated" "$(edit '.entries += [.entries[0]]')"
tampered "start lowered" "$(edit '.start.series["0.9"] = 40')"
tampered "migrated_from rewritten" "$(edit '.migrated_from = "'"$(git -C "$registry" rev-parse "$legacy_tip^")"'"')"
tampered "a record file added after the migration" \
  "mkdir -p assignments/0.10 && git show HEAD:versions.json | jq '.entries[-1].record' > assignments/0.10/9.json"
tampered "versions.json removed" "git rm -q versions.json"
ok "a history that changes, removes, reorders or repeats an entry, rewrites a receipt, start or the migrated revision, adds a record file after the migration or drops versions.json is refused"

# Late receipts (#319), on the migrated registry above: a promotion's receipt records what an already-landed merge
# carried, and never authorizes a delivery; a delayed one is an entry appended to versions.json like any other record. A receipt written for the first time after a later, higher release on the destination, and a retry of an
# existing receipt after one, keep the merge's own assignment, with and without the merge's own published tag. Delivering
# the older merge (verify, source) is still refused as a downgrade, and a bare commit, a merge bringing a commit that is
# not the source branch's, unrelated history, another destination, a tag naming another number and a conflicting
# receipt are refused without writing.
# receipt <merge> <destination>: the trusted job's own step for the push, its promote output printed; its run is 7003.
receipt() { trusted "$2" "$1" 0 > "$work/trusted.out" && cat "$work/runner/assignment"; }
fast4_receipt=$(receipt "$fast4" fast)   # a receipt the migration kept, retried before any later release
w8=$(integrate w8); publish; w8_out=$(assign "$w8" refs/remotes/origin/working 120 1)
w9=$(integrate w9); publish; w9_out=$(assign "$w9" refs/remotes/origin/working 121 1)
n8=$(value height "$w8_out") n9=$(value height "$w9_out")
[ "$(value major_minor "$w8_out")" = 0.10 ] && [ "$n9" = $((n8 + 1)) ] || fail "w8 and w9: $w8_out $w9_out"
fast8=$(merge_into fast "$w8" "Merge pull request #20 from x"); publish
fast9=$(merge_into fast "$w9" "Merge pull request #21 from x"); publish
git -C "$repo" tag "0.10.$n9-internal" "$fast9"   # the later merge is released first
# A delayed first receipt, without the merge's own publication: written, naming w8 and w8's own assignment receipt.
before=$(head_of)
out=$(receipt "$fast8" fast)
[ "$(git -C "$registry" diff --name-status "$before" "$(head_of)")" = "$(printf 'M\tversions.json')" ] \
  && versions | jq -e --arg p "promotions/fast/$fast8.json" '.entries[-1] | .path == $p and (has("registry") | not)' > /dev/null \
  || fail "the delayed receipt after the migration is not one appended entry"
grep -qx -- "arrival --branch fast --sha $fast8 --kind promotion --landed" "$work/arrival.log" \
  || fail "the late receipt was not checked as landed: $(cat "$work/arrival.log")"
[ "$(value commit "$out")" = "$w8" ] && [ "$(value height "$out")" = "$n8" ] \
  && [ "$(value registry "$out")" = "$(value registry "$w8_out")" ] && [ "$(value promotion "$out")" = "promotions/fast/$fast8.json" ] \
  || fail "the delayed first receipt of fast8: $out"
rm -f "$work/receipt.json"
(cd "$repo" && VERSION_FILE="$work/receipt.json" "$script" promote "$registry" "$product" "$fast8" fast 122 1) > /dev/null \
  && [ ! -e "$work/receipt.json" ] || fail "a receipt wrote a version file: a receipt never supplies a build's version"
record_at "promotions/fast/$fast8.json" | jq -e --arg c "$fast8" --arg i "$w8" --arg a "$(value registry "$w8_out")" \
  '.commit == $c and .integration == $i and .assignment == $a and .branch == "fast" and .run == "7003"' > /dev/null \
  || fail "the receipt does not record fast8's own merge and assignment"
# Delivering fast8 now is still a downgrade below 0.10.$n9-internal, for verify and source alike.
refused "delivering fast8 after a later release" 1 for_urgent verify "$fast8" fast "$(git -C "$repo" rev-parse "$fast8^1")"
grep -q "would go below 0.10.$n9" "$work/err" || fail "the downgrade was not named: $(cat "$work/err")"
refused "the source of fast8 after a later release" 1 for_urgent source "$fast8" fast refs/remotes/origin/working
# A retry of the existing receipt after the later release: the same answer, nothing written.
before=$(head_of)
[ "$(receipt "$fast8" fast)" = "$out" ] && [ "$(head_of)" = "$before" ] || fail "a retry of fast8's receipt after a later release"
# With the merge's own publication: fast8 released as its own number; a retry still holds and a receipt for fast9,
# written after both releases, too.
[ "$(receipt "$fast4" fast)" = "$fast4_receipt" ] && [ "$(head_of)" = "$before" ] \
  || fail "a retry of a receipt the migration kept, after a later release"
git -C "$repo" tag "0.10.$n8-internal" "$fast8"
[ "$(receipt "$fast8" fast)" = "$out" ] && [ "$(head_of)" = "$before" ] || fail "a retry of fast8's receipt with its own release"
out9=$(receipt "$fast9" fast)
[ "$(value commit "$out9")" = "$w9" ] && [ "$(value height "$out9")" = "$n9" ] || fail "fast9's receipt with both releases: $out9"
ok "after the migration, a delayed first receipt and a retried receipt (one the migration kept too) after a later release keep the merge's own assignment and authorize no delivery"

# Refusals, none of which writes.
refused "a commit that is not on fast" 1 receipt "$w8" fast
refused "a bare commit on fast, no merge" 1 receipt "$fast_only" fast
grep -q "not a merge of two commits" "$work/err" || fail "the bare commit was refused for another reason: $(cat "$work/err")"
refused "fast8 as a dev merge" 1 receipt "$fast8" dev
copy=$(git -C "$repo" commit-tree "$w8^{tree}" -p "$w8" -m "copy of w8 made on no branch")
stray=$(merge_into fast "$copy" "Merge pull request #22 from x"); publish
refused "a merge bringing a commit that is not working's" 1 receipt "$stray" fast
grep -q "not in the history of its source branch working" "$work/err" || fail "the stray source was refused for another reason: $(cat "$work/err")"
orphan=$(git -C "$repo" commit-tree "$w9^{tree}" -m "unrelated history with w9's files")
unrelated=$(git -C "$repo" switch -q fast && git -C "$repo" merge -q --no-ff --allow-unrelated-histories -s ours -m "Merge pull request #23 from x" "$orphan" \
  && git -C "$repo" rev-parse HEAD); git -C "$repo" switch -q working; publish
refused "a merge of unrelated history" 1 receipt "$unrelated" fast
git -C "$repo" tag 0.10.999-internal "$fast8"
refused "a receipt for a merge tagged with another number" 1 receipt "$fast8" fast
grep -q "contradicts the assignment" "$work/err" || fail "the wrong tag was refused for another reason: $(cat "$work/err")"
git -C "$repo" tag -d 0.10.999-internal > /dev/null
git -C "$repo" tag "0.10.$n8-pre-release" "$fast8"
refused "a receipt for a fast merge carrying dev's tag" 1 receipt "$fast8" fast
grep -q "is not fast's" "$work/err" || fail "the other channel's tag was refused for another reason: $(cat "$work/err")"
git -C "$repo" tag -d "0.10.$n8-pre-release" > /dev/null
# A receipt already in the registry for a merge, naming another integration than the merge carries: the writer finds it
# and refuses it rather than answer or write a second one.
w10=$(integrate w10); publish; assign "$w10" refs/remotes/origin/working 125 1 > /dev/null
fast10=$(merge_into fast "$w10" "Merge pull request #24 from x"); publish
snapshot=$(head_of)
editor
jq --arg c "$fast10" --argjson r "$(record_at "promotions/fast/$fast8.json")" \
  '.entries += [{path: ("promotions/fast/" + $c + ".json"), record: ($r | .commit = $c)}]' "$edit/versions.json" > "$edit/x" \
  && mv "$edit/x" "$edit/versions.json"
git -C "$edit" commit -q -am "conflicting receipt"; git -C "$edit" push -q origin release-versions
refused "a conflicting receipt" 1 receipt "$fast10" fast
grep -q "conflicting promotion receipt" "$work/err" || fail "the conflicting receipt was refused for another reason: $(cat "$work/err")"
git -C "$registry" update-ref refs/heads/release-versions "$snapshot"
refused "a landed promotion GitHub does not show" 1 trusted fast "$fast10" 1
grep -qx -- "arrival --branch fast --sha $fast10 --kind promotion --landed" "$work/arrival.log" || fail "the evidence was not asked as landed"
ok "a receipt is refused for a commit off fast, a bare commit, another destination, a stray or unrelated source, a tag of another number or channel, and a conflicting receipt"

# Across the migration (#318 and #331's shape), in a history of its own: two integrations numbered before the migration
# and promoted to fast with no receipt (the trusted job never wrote one), the registry migrated, a later integration
# promoted and released above them; then the protected writer records each earlier merge's receipt (promote, as it runs
# outside the per-push job). Each is one entry appended after the migration that keeps the assignment the migration
# kept, with that assignment's own receipt; a retry writes nothing; delivering either is still refused below the release.
repo="$work/across"
git init -q -b working "$repo"; identity "$repo"
props 0.2
tools_into "$repo"; cp "$here/release-versions-import.json" "$repo/eng/"
evidence_stand_in
printf '%s\n' eng/release-versions-import.json eng/work/ >> "$repo/.git/info/exclude"
commit start > /dev/null
base=$(git -C "$repo" rev-parse HEAD)
for branch in fast dev main; do git -C "$repo" branch "$branch"; done
new_registry '{"0.2": 39}' "$base"
c39=$(integrate c39); publish; c39_out=$(assign "$c39" refs/remotes/origin/working 201 1)
c40=$(integrate c40); publish; c40_out=$(assign "$c40" refs/remotes/origin/working 202 1)
[ "$(value height "$c39_out") $(value height "$c40_out")" = "39 40" ] || fail "across: the numbers before the migration: $c39_out $c40_out"
f39=$(merge_into fast "$c39" "Merge pull request #318 from x"); f40=$(merge_into fast "$c40" "Merge pull request #331 from x"); publish
[ -z "$(git -C "$registry" ls-tree --name-only release-versions promotions)" ] || fail "across: a receipt before the migration"
legacy_tip=$(head_of)
out=$(migrate); migration=$(head_of)
[ "$(value migrated "$out")" = 2 ] && [ "$(git -C "$registry" rev-parse "$migration^")" = "$legacy_tip" ] || fail "across: the migration: $out"
c41=$(integrate c41); publish; c41_out=$(assign "$c41" refs/remotes/origin/working 203 1)
f41=$(merge_into fast "$c41" "Merge pull request #340 from x"); publish
trusted fast "$f41" 0 > /dev/null || fail "across: the later promotion"
git -C "$repo" tag "0.2.$(value height "$c41_out")-internal" "$f41"
backfill() { (cd "$repo" && "$script" promote "$registry" "$product" "$1" fast 301 1); }
# across_receipt <merge> <integration> <its assignment's answer>
across_receipt() {
  local merge=$1 integration=$2 assigned=$3 before after out
  before=$(head_of)
  out=$(backfill "$merge")
  [ "$(value commit "$out")" = "$integration" ] && [ "$(value height "$out")" = "$(value height "$assigned")" ] \
    && [ "$(value registry "$out")" = "$(value registry "$assigned")" ] && [ "$(value promotion "$out")" = "promotions/fast/$merge.json" ] \
    && [ "$(git -C "$registry" diff --name-status "$before" "$(head_of)")" = "$(printf 'M\tversions.json')" ] \
    && versions | jq -e --arg p "promotions/fast/$merge.json" --arg i "$integration" --arg a "$(value registry "$assigned")" \
      '.entries[-1] | .path == $p and .record.integration == $i and .record.assignment == $a and .record.run == "301" and
       (has("registry") | not)' > /dev/null \
    || fail "across: the receipt of $merge after the migration: $out"
  after=$(head_of)
  [ "$(backfill "$merge")" = "$out" ] && [ "$(head_of)" = "$after" ] || fail "across: a retry of $merge's receipt wrote"
  [ "$(value registry "$(lookup "$integration")")" = "$(value registry "$assigned")" ] || fail "across: $integration's lookup changed"
  refused "across: delivering $merge below the release" 1 for_urgent verify "$merge" fast "$(git -C "$repo" rev-parse "$merge^1")"
  grep -q "would go below 0.2.41" "$work/err" || fail "across: $merge's delivery was refused for another reason: $(cat "$work/err")"
}
across_receipt "$f39" "$c39" "$c39_out"
across_receipt "$f40" "$c40" "$c40_out"
[ -z "$(git -C "$registry" diff --name-only "$migration" release-versions -- assignments synced promotions start.json)" ] \
  || fail "across: a record file was written after the migration"
ok "across the migration, receipts recorded late for merges numbered before it are appended entries keeping their assignments; delivery stays refused"

# Lookup of a commit that can never be assigned (in a history of its own, imported): the base and anything in its
# history with no record is refused at once (1), while an imported record before the base is still found, and a commit
# after the base with no record yet still waits (75) and is found once assigned, also while a reader waits.
repo="$work/lookup-base"
git init -q -b working "$repo"; identity "$repo"
props 0.2
tools_into "$repo"
commit lookup-start > /dev/null
k39=$(integrate_legacy k39); k_unassigned=$(integrate_legacy k_unassigned); k_base=$(integrate_legacy k_base)
k_feature=$(git -C "$repo" rev-parse k_unassigned~1)   # a commit of a branch merged before the base
registry="$work/lookup-base-registry.git"
git init -q --bare -b release-versions "$registry"
BASE=$k_base import_file "$work/lookup-base.json" "39:$k39:301"
import_into "$work/lookup-base.json" > /dev/null || fail "lookup-base: the import"
out=$(lookup "$k39")
[ "$(value major_minor "$out").$(value height "$out")" = 0.2.39 ] || fail "lookup-base: the imported record before the base: $out"
for case in "the base|$k_base" "an integration before the base with no record|$k_unassigned" \
  "a branch commit merged before the base|$k_feature"; do
  refused "lookup-base: $(cut -d'|' -f1 <<< "$case")" 1 lookup "${case#*|}"
  grep -q "the registry's base or in its history" "$work/err" || fail "lookup-base: ${case%%|*} was refused for another reason: $(cat "$work/err")"
done
refused "lookup-base: the base on main" 1 lookup "$k_base" main
grep -q "is not an urgent fix on main" "$work/err" || fail "lookup-base: the base on main was refused for another reason: $(cat "$work/err")"
k_later=$(integrate k_later); tip=$(git -C "$repo" rev-parse working)
refused "lookup-base: a later integration not assigned yet" 75 lookup "$k_later"
refused "lookup-base: a waiting lookup of it that never sees it" 75 env RELEASE_VERSIONS_WAIT=2x0 bash -c 'cd "$1" && "$2" lookup "$3" "$product" "$4"' \
  _ "$repo" "$script" "$registry" "$k_later"
echo "cd '$repo' && '$script' assign '$registry' $product $k_later $tip 302 1" > "$work/on-second-clone"
out=$(cd "$repo" && RELEASE_VERSIONS_WAIT=3x0 "$script" lookup "$registry" "$product" "$k_later") || fail "lookup-base: the waiting lookup failed"
[ ! -e "$work/on-second-clone" ] && [ "$(value commit "$out")" = "$k_later" ] && [ "$(value major_minor "$out").$(value height "$out")" = 0.2.49 ] \
  || fail "lookup-base: the waiting lookup did not return the assignment that landed while it waited: $out"
[ "$(value registry "$(lookup "$k_later")")" = "$(value registry "$out")" ] || fail "lookup-base: the later lookup gave another receipt"
ok "a lookup of the base or anything before it with no record is refused at once; imported records are found, and a later commit still waits"

# The migration's own revision holds exactly the records and start it migrates, and nothing more (in a history of its
# own): a copy of the registry whose migration commit already holds the next, legitimate append is refused by every
# reader with no write, while the same append made after the real migration is accepted and the next one too.
repo="$work/first-revision"
git init -q -b working "$repo"; identity "$repo"
props 0.2
tools_into "$repo"
commit first-revision-start > /dev/null
base=$(git -C "$repo" rev-parse HEAD)
new_registry '{"0.2": 60}' "$base"
r1=$(integrate r1); r2=$(integrate r2); tip=$(git -C "$repo" rev-parse working)
assign "$r1" "$tip" 401 1 > /dev/null; assign "$r2" "$tip" 402 1 > /dev/null
collapsed="$work/first-revision-collapsed.git"
git clone -q --bare "$registry" "$collapsed"          # the registry as it was before the migration
migrate > /dev/null
r3=$(integrate r3); tip=$(git -C "$repo" rev-parse working)
[ "$(value height "$(assign "$r3" "$tip" 403 1)")" = 62 ] || fail "first revision: the append after the migration"
appended=$(versions)
copy=$(mktemp -d "$work/collapse.XXXX")/w
git clone -q --branch release-versions "$collapsed" "$copy"; identity "$copy"
printf '%s\n' "$appended" > "$copy/versions.json"
git -C "$copy" add versions.json; git -C "$copy" commit -q -m "migrate with the next entry already in it"
git -C "$copy" push -q origin release-versions
[ "$(git -C "$collapsed" diff-tree --no-commit-id --name-status -r release-versions)" = "$(printf 'A\tversions.json')" ] \
  && [ "$(git -C "$collapsed" show release-versions:versions.json | jq '.entries | length')" = 3 ] \
  || fail "first revision: the collapsed copy is not one commit adding versions.json with the two records and the next"
good=$registry registry=$collapsed
r4=$(integrate r4); tip=$(git -C "$repo" rev-parse working)
refused "first revision holding a later entry: lookup" 1 lookup "$r1"
grep -q "does not hold exactly the records and start" "$work/err" || fail "first revision: refused for another reason: $(cat "$work/err")"
refused "first revision holding a later entry: lookup of that entry" 1 lookup "$r3"
refused "first revision holding a later entry: assign" 1 assign "$r4" "$tip" 404 1
registry=$good
out=$(assign "$r4" "$tip" 404 1)
[ "$(value height "$out")" = 63 ] && [ "$(versions | jq '.entries | length')" = 4 ] \
  && [ "$(git -C "$registry" diff-tree --no-commit-id --name-status -r release-versions)" = "$(printf 'M\tversions.json')" ] \
  || fail "first revision: the next append on the real migration: $out"
ok "the migration's own revision holds exactly the records and start it migrates; one holding a later entry is refused"

# The change records (#319), in a history of its own. Numbers issued before identifiers (imported: 49 and 50, merges
# with no record) keep their answers and record no change. From then on every new integration adds its own record,
# docs/changes/<change>.json, and its assignment records the change (51 and 52 here), in versions.json after the
# migration. Two independent changes from one base merge in either order with no conflict and take their numbers in
# merge order. A missing, edited, removed, doubled, misnamed, malformed, misplaced or linked record, and one another
# change's file already holds, are refused without writing. A promotion selects 51 by its record after 52 exists, only
# when the merge holds exactly 51's tree and brings 51 itself (a merge bringing 52 whose result is 51's tree selects
# nothing), and the queue's 47 left in a version file is refused. Retries and lookups keep every earlier answer, the
# migrated entries stay exactly as migrated, and a registry missing or carrying one identifier twice stops every reader.
repo="$work/change-records"
git init -q -b working "$repo"; identity "$repo"
props 0.2
tools_into "$repo"
commit change-start > /dev/null
l1=$(integrate_legacy l1); l2=$(integrate_legacy l2); base=$l2
registry="$work/change-records-registry.git"
git init -q --bare -b release-versions "$registry"
BASE=$l2 import_file "$work/change-records-import.json" "49:$l1:401" "50:$l2:402"
jq '.series = {"0.2": 51}' "$work/change-records-import.json" > "$work/change-records-import.next" \
  && mv "$work/change-records-import.next" "$work/change-records-import.json"
import_into "$work/change-records-import.json" > /dev/null || fail "change: the import of 49 and 50"
l1_answer=$(lookup "$l1"); l2_answer=$(lookup "$l2")
[ "$(value height "$l1_answer")" = 49 ] && [ "$(value height "$l2_answer")" = 50 ] || fail "change: the numbers from before identifiers"
migrate > /dev/null
migrated_entries=$(versions | jq -c .entries)
w=$(integrate w); x=$(integrate x); a_w=$(added_by "$w"); a_x=$(added_by "$x")
[[ $a_w =~ ^[0-9a-f]{64}$ && $a_x =~ ^[0-9a-f]{64}$ && $a_w != "$a_x" ]] || fail "change: W and X do not each add their own record"
tip=$(git -C "$repo" rev-parse working)
out=$(assign "$w" "$tip" 503 1); w_receipt=$(value registry "$out")
[ "$(value height "$out")" = 51 ] || fail "change: W got $out"
[ "$(value height "$(assign "$x" "$tip" 504 1)")" = 52 ] || fail "change: X did not get 52"
versions | jq -e --arg w "$w" --arg x "$x" --arg aw "$a_w" --arg ax "$a_x" '
  [.entries[] | select(.path | startswith("assignments/")) | .record] as $r |
  ($r | map(select(.commit == $w))[0].change) == $aw and ($r | map(select(.commit == $x))[0].change) == $ax and
  ($r | map(select(.patch == 49 or .patch == 50)) | all(has("change") | not))' > /dev/null \
  || fail "change: the new entries do not record their changes, or an earlier entry gained one: $(versions | jq -c .entries)"
[ "$(versions | jq -c ".entries[:$(jq length <<< "$migrated_entries")]")" = "$migrated_entries" ] \
  || fail "change: the migrated entries changed"
# A retry and a lookup keep 51 and its receipt; the earlier answers are unchanged.
before=$(head_of)
[ "$(value registry "$(assign "$w" "$tip" 503 2)")" = "$w_receipt" ] && [ "$(head_of)" = "$before" ] || fail "change: W's retry"
[ "$(value height "$(lookup "$w")")" = 51 ] || fail "change: W's lookup"
[ "$(lookup "$l1")" = "$l1_answer" ] && [ "$(lookup "$l2")" = "$l2_answer" ] || fail "change: an earlier answer changed"
# W promoted after 52 exists (working has advanced to X): a merge bringing W with W's tree selects 51 by its record;
# the queue's 47 is refused.
promoted=$(git -C "$repo" commit-tree -p "$base" -p "$w" -m "promote W" "$w^{tree}")
out=$(VERSION_FILE="$work/change-expired.json" source_of "$promoted" fast "$tip")
[ "$(value height "$out")" = 51 ] && [ "$(value commit "$out")" = "$w" ] && [ "$(value registry "$out")" = "$w_receipt" ] \
  || fail "change: W's promotion after 52: $out"
printf '{"major_minor":"0.2","height":47,"hash":"%s"}\n' "${w:0:7}" > "$work/change-queue.json"
refused "change: the queue's 47 for W's promotion" 1 env VERSION_FILE="$work/change-queue.json" bash -c 'cd "$1" && shift && "$@"' _ "$repo" "$script" source "$registry" "$product" "$promoted" fast "$tip"
grep -q "does not hold the registry's assignment" "$work/err" || fail "change: the queue's 47 refused for another reason: $(cat "$work/err")"
# A merge bringing X whose result is W's earlier tree: it selects W's record by its tree, but it brings X, so refused.
reverted=$(git -C "$repo" commit-tree -p "$base" -p "$x" -m "promote X, resolved to W's tree" "$w^{tree}")
refused_source "change: a merge bringing X with W's tree" "$reverted" fast "$tip"
grep -q "brings $x, whose tree is not exactly the selected integration $w's" "$work/err" \
  || fail "change: the merge bringing X with W's tree refused for another reason: $(cat "$work/err")"
# Its receipt (promote, landed: the merge on fast's first-parent line, from working) is refused the same way.
git -C "$repo" update-ref refs/remotes/origin/fast "$reverted"; git -C "$repo" update-ref refs/remotes/origin/working "$tip"
refused "change: the receipt of a merge bringing X with W's tree" 1 bash -c 'cd "$1" && shift && "$@"' _ "$repo" "$script" promote "$registry" "$product" "$reverted" fast 509 1
grep -q "brings $x, whose tree is not exactly the selected integration $w's" "$work/err" \
  || fail "change: the receipt of the merge bringing X with W's tree refused for another reason: $(cat "$work/err")"
git -C "$repo" update-ref -d refs/remotes/origin/fast; git -C "$repo" update-ref -d refs/remotes/origin/working
# W's record in another tree (W's files and one more), and W's promotion asked of another product: refused.
git -C "$repo" switch -q -c w-plus "$w"; commit w-plus > /dev/null; git -C "$repo" switch -q working
other_tree=$(git -C "$repo" commit-tree -p "$base" -p "$(git -C "$repo" rev-parse w-plus)" -m "promote W and more" "w-plus^{tree}")
git -C "$repo" cat-file -e "$other_tree:docs/changes/$a_w.json" || fail "change: the other tree lost W's record"
refused_source "change: W's record in another tree" "$other_tree" fast "$tip"
grep -q "no assignment carrying one of $other_tree's change records has exactly its tree" "$work/err" \
  || fail "change: the other tree refused for another reason: $(cat "$work/err")"
# A record no assignment carries selects nothing, whatever else the tree matches: no way round the records.
git -C "$repo" switch -q -c unassigned working; commit unassigned-a > /dev/null; record_for unassigned > /dev/null
git -C "$repo" add -A; git -C "$repo" commit -q -m unassigned; git -C "$repo" switch -q working
unassigned=$(git -C "$repo" commit-tree -p "$base" -p "$(git -C "$repo" rev-parse unassigned)" -m "promote an unassigned change" "unassigned^{tree}")
refused_source "change: a promotion of a record no assignment carries" "$unassigned" fast "$tip"
grep -q "no assignment carrying one of $unassigned's change records has exactly its tree" "$work/err" \
  || fail "change: the unassigned record refused for another reason: $(cat "$work/err")"
refused "change: W's promotion asked of another product" 1 bash -c 'cd "$1" && shift && "$@"' _ "$repo" "$script" source "$registry" "$second_product" "$promoted" fast "$tip"
# integrate_with <name> <edit>: a pull request whose head is working plus one commit made by the shell command <edit>
# (run in the product checkout), merged into working.
integrate_with() {
  git -C "$repo" switch -q -c "$1" working
  commit "$1-a" > /dev/null
  (cd "$repo" && eval "$2")
  git -C "$repo" add -A; git -C "$repo" commit -q --allow-empty -m "$1's change record"   # empty when <edit> adds nothing
  git -C "$repo" switch -q working
  git -C "$repo" merge -q --no-ff -m "merge $1" "$1"
  git -C "$repo" rev-parse HEAD
}
# Each refused record: refused, nothing written, working left as it was. The fields are split on |, so an edit never
# holds one (record_for prints the path it writes).
y_hex=$(printf y | shasum -a 256 | cut -c1-64)
for case in "missing|true|adds no change record" \
  "removed|git rm -q docs/changes/$a_w.json|edits, removes, renames or retypes" \
  "edited|printf ' ' >> docs/changes/$a_w.json|edits, removes, renames or retypes" \
  "doubled|record_for doubled-1 > /dev/null; record_for doubled-2 > /dev/null|adds 2 change records" \
  "misnamed|f=\$(record_for misnamed); mv \$f docs/changes/$y_hex.json|its inputs give" \
  "repeated|printf '{\"format\": 1, \"format\": 1}' > docs/changes/$y_hex.json|names a field twice" \
  "typed|f=\$(record_for typed); jq -c '.format = \"1\"' \$f > t && mv t \$f|does not hold exactly" \
  "misplaced|echo note > docs/changes/notes.txt|is not a change record's path" \
  "linked|f=\$(record_for linked); mv \$f $work/linked-record.json; ln -s $work/linked-record.json \$f|is not a regular file"; do
  IFS='|' read -r name edit reason <<< "$case"
  kept=$(git -C "$repo" rev-parse working)
  bad=$(integrate_with "bad-$name" "$edit"); tip=$(git -C "$repo" rev-parse working)
  refused "change: a $name record" 1 assign "$bad" "$tip" 505 1
  grep -q "$reason" "$work/err" || fail "change: the $name record refused for another reason: $(cat "$work/err")"
  git -C "$repo" reset -q --hard "$kept"
done
# W's own record copied onto a branch from before W: working already holds that file, so the merge adds no record.
kept=$(git -C "$repo" rev-parse working)
git -C "$repo" switch -q -c copied "$base"; commit copied-a > /dev/null
mkdir -p "$repo/docs/changes"; git -C "$repo" show "$w:docs/changes/$a_w.json" > "$repo/docs/changes/$a_w.json"
git -C "$repo" add -A; git -C "$repo" commit -q -m "W's record copied"; git -C "$repo" switch -q working
git -C "$repo" merge -q --no-ff -m "merge copied" copied; copied=$(git -C "$repo" rev-parse HEAD); tip=$copied
refused "change: W's record copied" 1 assign "$copied" "$tip" 505 1
grep -q "adds no change record" "$work/err" || fail "change: the copied record refused for another reason: $(cat "$work/err")"
git -C "$repo" reset -q --hard "$kept"
# A record in another layout and field order is read as the checks read it.
y=$(integrate_with y "f=\$(record_for y); jq '{previous, branch, source, destination, change, algorithm, format}' \$f > t && mv t \$f")
tip=$(git -C "$repo" rev-parse working); a_y=$(added_by "$y")
[ "$(value height "$(assign "$y" "$tip" 506 1)")" = 53 ] || fail "change: Y after the refusals did not get 53"
[ "$(versions | jq -r --arg y "$y" '.entries[] | select(.record.commit == $y) | .record.change')" = "$a_y" ] \
  || fail "change: Y's record, in another layout and order, was not read as the checks read it"
# A registry carrying one identifier twice, or none at all: every reader stops.
snapshot=$(head_of)
editor
jq --arg aw "$a_w" --arg p "$product" '.entries += [{path: "assignments/0.2/54.json", record: {product: $p, series: "0.2",
  patch: 54, commit: ("1" * 40), tree: ("2" * 40), predecessor: ("3" * 40), run: "507", attempt: "1", change: $aw}}]' \
  "$edit/versions.json" > "$edit/versions.next" && mv "$edit/versions.next" "$edit/versions.json"
git -C "$edit" add versions.json; git -C "$edit" commit -q -m "a second record of W's identifier"; git -C "$edit" push -q origin release-versions
refused "change: a lookup with one identifier on two records" 1 lookup "$w"
grep -q "two records carry the change $a_w" "$work/err" || fail "change: the duplicate refused for another reason: $(cat "$work/err")"
refused "change: a promotion with one identifier on two records" 1 source_of "$promoted" fast "$tip"
restore
# A record for a commit that adds a change record but names none: never taken for one made before identifiers.
plain=$(git -C "$repo" rev-parse unassigned)
a_plain=$(basename "$(git -C "$repo" diff --name-only "$plain^1" "$plain" -- docs/changes/)" .json)
editor
jq --arg c "$plain" --arg t "$(git -C "$repo" rev-parse "$plain^{tree}")" --arg p "$product" '.entries += [{path:
  "assignments/0.2/60.json", record: {product: $p, series: "0.2", patch: 60, commit: $c, tree: $t, predecessor: ("3" * 40),
  run: "508", attempt: "1"}}]' "$edit/versions.json" > "$edit/versions.next" && mv "$edit/versions.next" "$edit/versions.json"
git -C "$edit" add versions.json; git -C "$edit" commit -q -m "a record without its commit's identifier"; git -C "$edit" push -q origin release-versions
refused "change: a lookup of a record missing its commit's identifier" 1 lookup "$plain"
grep -q "names change '', but $plain adds the change record '$a_plain'" "$work/err" \
  || fail "change: the record without its identifier refused for another reason: $(cat "$work/err")"
restore
# The registry missing: the absent path is given to source alone, while refused keeps reading the real registry to show
# nothing changed. Refused for that reason, with no version file and nothing made at the absent path.
absent="$work/no-such-registry.git"
refused "change: a promotion with the registry missing" 1 env VERSION_FILE="$work/change-missing.json" bash -c 'cd "$1" && shift && "$@"' _ "$repo" "$script" source "$absent" "$product" "$promoted" fast "$tip"
grep -q "cannot read the registry" "$work/err" || fail "change: the missing registry refused for another reason: $(cat "$work/err")"
[ ! -e "$work/change-missing.json" ] || fail "change: a version file was written with the registry missing"
[ ! -e "$absent" ] || fail "change: the missing registry's path was created"
ok "the change records: 51 and 52 keep their changes after the migration, a promotion selects 51 by its record after 52 only with W's tree and W brought, the queue's 47, missing, edited, removed, doubled, misnamed, malformed, misplaced, linked and copied records, duplicates and a missing registry are refused, and every earlier answer stands"

# Two independent changes from one base (#319's concurrent pull requests), merged in both orders: no conflict in
# docs/changes, each adds only its own record, and the numbers follow merge order, the second waiting for the first.
for order in "p q" "q p"; do
  read -r one two <<< "$order"
  repo="$work/concurrent-$one$two"
  git init -q -b working "$repo"; identity "$repo"
  props 0.2
  tools_into "$repo"
  commit concurrent-start > /dev/null
  base=$(git -C "$repo" rev-parse HEAD)
  new_registry '{"0.2": 90}' "$base"
  for name in p q; do
    git -C "$repo" switch -q -c "$name" "$base"; commit "$name-a" > /dev/null; record_for "$name" > /dev/null
    commit "$name-b" > /dev/null; git -C "$repo" switch -q working
  done
  git -C "$repo" merge -q --no-ff -m "merge $one" "$one" || fail "concurrent $order: $one did not merge"
  first=$(git -C "$repo" rev-parse HEAD)
  git -C "$repo" merge -q --no-ff -m "merge $two" "$two" || fail "concurrent $order: $two conflicted with $one"
  second=$(git -C "$repo" rev-parse HEAD); tip=$second
  [ -z "$(git -C "$repo" diff --name-only --diff-filter=U)" ] || fail "concurrent $order: a conflict was left"
  [ "$(git -C "$repo" diff --name-only "$first" "$second" -- docs/changes/ | wc -l | tr -d ' ')" = 1 ] \
    && [ "$(git -C "$repo" ls-tree -r --name-only "$second" -- docs/changes/ | wc -l | tr -d ' ')" = 2 ] \
    || fail "concurrent $order: the second merge does not add exactly its own record beside the first's"
  refused "concurrent $order: $two before $one" 75 assign "$second" "$tip" 702 1
  [ "$(value height "$(assign "$first" "$tip" 701 1)")" = 90 ] && [ "$(value height "$(assign "$second" "$tip" 702 1)")" = 91 ] \
    || fail "concurrent $order: not 90 and 91 in merge order"
  [ "$(record_at assignments/0.2/90.json | jq -r .change)" = "$(basename "$(git -C "$repo" diff --name-only "$first^1" "$first" -- docs/changes/)" .json)" ] \
    && [ "$(record_at assignments/0.2/91.json | jq -r .change)" = "$(basename "$(git -C "$repo" diff --name-only "$first" "$second" -- docs/changes/)" .json)" ] \
    || fail "concurrent $order: a number records another change"
done
ok "two independent changes from one base merge in both orders with no conflict, each adding only its own record, and take 90 and 91 in merge order"

# --- parser failures begin
# The change record reader (change_of, validate.py added_change), read by every command that verifies an ordinary
# record: a script run without its reader beside it (a copy of eng/release-versions.sh alone), a reader that fails, one
# that answers anything but an identifier, and one that answers nothing for a merge that adds a record each refuse the
# integration, its lookup and its promotion with nothing written; the script beside its reader assigns, looks up and
# promotes as before. A record written without its change is refused by every reader.
repo="$work/parser-failures"
git init -q -b working "$repo"; identity "$repo"
props 0.2
tools_into "$repo"
commit parser-start > /dev/null
base=$(git -C "$repo" rev-parse HEAD)
new_registry '{"0.2": 80}' "$base"
copied="$work/parser-copied"; mkdir -p "$copied"; cp "$script" "$copied/"
broken="$work/parser-broken"; mkdir -p "$broken/work"; cp "$script" "$broken/"
odd="$work/parser-odd"; mkdir -p "$odd/work"; cp "$script" "$odd/"
silent="$work/parser-silent"; mkdir -p "$silent/work"; cp "$script" "$silent/"
printf 'raise RuntimeError("the reader cannot start")\n' > "$broken/work/validate.py"
printf 'CHANGES_DIR = "docs/changes"\ndef added_change(base, head):\n    return ("p", "b", "not an identifier", ())\n' > "$odd/work/validate.py"
printf 'CHANGES_DIR = "docs/changes"\ndef added_change(base, head):\n    return None\n' > "$silent/work/validate.py"
through() { local tool=$1; shift; (cd "$repo" && "$tool" "$@"); } # through <script> <command...>, in the product checkout
migrate > /dev/null
entries() { versions | jq '.entries | length'; }
files() { git -C "$registry" ls-tree -r --name-only release-versions assignments | tr '\n' ' '; }
migrated=$(entries); migrated_files=$(files)
first=$(integrate p-first); tip=$(git -C "$repo" rev-parse working)
a_first=$(basename "$(git -C "$repo" diff --name-only "$first^1" "$first" -- docs/changes/)" .json)
# The integration: refused by each script that cannot read its record.
for case in "a copied script|$copied/release-versions.sh|needs its reader, eng/work/validate.py" \
  "a failing reader|$broken/release-versions.sh|the reader cannot start" \
  "a reader answering no identifier|$odd/release-versions.sh|the reader gave no change identifier" \
  "a reader answering nothing|$silent/release-versions.sh|adds no change record"; do
  IFS='|' read -r name tool reason <<< "$case"
  refused "parser: the integration through $name" 1 through "$tool" assign "$registry" "$product" "$first" "$tip" 602 1
  grep -q "$reason" "$work/err" || fail "parser: $name refused for another reason: $(cat "$work/err")"
  [ "$(entries)" = "$migrated" ] && [ "$(files)" = "$migrated_files" ] || fail "parser: $name wrote a record"
done
# The positive control: the script beside its reader assigns 80 with the change.
out=$(assign "$first" "$tip" 605 1)
[ "$(value height "$out")" = 80 ] || fail "parser: the integration got $out"
[ "$(entries)" = $((migrated + 1)) ] && [ "$(files)" = "$migrated_files" ] \
  || fail "parser: 80 is not exactly one appended entry with no new file: $(entries) entries, files $(files)"
[ "$(record_at assignments/0.2/80.json | jq -r .change)" = "$a_first" ] || fail "parser: 80 does not record the change"
# Its lookup and its promotion need the reader.
promoted=$(git -C "$repo" commit-tree -p "$base" -p "$first" -m "promote the first" "$first^{tree}")
for tool in "$copied/release-versions.sh" "$broken/release-versions.sh" "$odd/release-versions.sh" "$silent/release-versions.sh"; do
  refused "parser: the lookup through $tool" 1 through "$tool" lookup "$registry" "$product" "$first"
  rm -f "$work/parser-promoted.json"
  refused "parser: the promotion through $tool" 1 env VERSION_FILE="$work/parser-promoted.json" bash -c 'cd "$1" && shift && "$@"' _ "$repo" "$tool" source "$registry" "$product" "$promoted" fast "$tip"
  [ ! -e "$work/parser-promoted.json" ] || fail "parser: the promotion through $tool wrote a version file"
  # The copied script's promotion reads the records' folder before any record: refused for its reader all the same,
  # with nothing loaded.
  if [ "$tool" = "$copied/release-versions.sh" ]; then
    grep -q "needs its reader, eng/work/validate.py, beside this script" "$work/err" && ! grep -qE "Traceback|ModuleNotFoundError" "$work/err" \
      || fail "parser: the promotion through a copied script refused for another reason: $(cat "$work/err")"
  fi
done
[ "$(value height "$(lookup "$first")")" = 80 ] || fail "parser: the lookup of 80"
out=$(VERSION_FILE="$work/parser-promoted.json" source_of "$promoted" fast "$tip")
[ "$(value height "$out")" = 80 ] && [ "$(value commit "$out")" = "$first" ] || fail "parser: the promotion of 80: $out"
# A record written without its commit's change: refused by the lookup and the promotion of every script.
second=$(integrate p-second); tip=$(git -C "$repo" rev-parse working)
a_second=$(basename "$(git -C "$repo" diff --name-only "$second^1" "$second" -- docs/changes/)" .json)
snapshot=$(head_of)
editor
jq --arg c "$second" --arg t "$(git -C "$repo" rev-parse "$second^{tree}")" --arg pre "$first" --arg p "$product" '.entries += [{path:
  "assignments/0.2/81.json", record: {product: $p, series: "0.2", patch: 81, commit: $c, tree: $t, predecessor: $pre,
  run: "606", attempt: "1"}}]' "$edit/versions.json" > "$edit/versions.next" && mv "$edit/versions.next" "$edit/versions.json"
git -C "$edit" add -A; git -C "$edit" commit -q -m "81 without its change"; git -C "$edit" push -q origin release-versions
promoted_second=$(git -C "$repo" commit-tree -p "$base" -p "$second" -m "promote the second" "$second^{tree}")
for tool in "$script" "$copied/release-versions.sh" "$broken/release-versions.sh"; do
  refused "parser: the lookup of a record without its change through $tool" 1 through "$tool" lookup "$registry" "$product" "$second"
  rm -f "$work/parser-promoted.json"
  refused "parser: the promotion of a record without its change through $tool" 1 env VERSION_FILE="$work/parser-promoted.json" bash -c 'cd "$1" && shift && "$@"' _ "$repo" "$tool" source "$registry" "$product" "$promoted_second" fast "$tip"
  [ ! -e "$work/parser-promoted.json" ] || fail "parser: the promotion of 81 through $tool wrote a version file"
done
grep -q "names change '', but $second adds the change record '$a_second'" <(through "$script" lookup "$registry" "$product" "$second" 2>&1 || true) \
  || fail "parser: the record without its change is refused for another reason"
restore
ok "the change record reader: a copied script (for its reader, whichever read comes first), a failing reader, one answering no identifier and one answering nothing refuse the integration, its lookup and its promotion with nothing written; a record without its change is refused"
# --- parser failures end

# The writer's own check of the landed change identifier (release-number.yml, the step before the write token), run as
# the workflow runs it, with GitHub's evidence (eng/work/validate.py landed_change, tested with a fake API in
# eng/work/test_validate.py) answered by a stand-in that logs each question. A new integration is asked about and goes on
# to its number with the identifier checked; anything the check refuses or cannot read fails the step before any write.
# A commit already assigned, an identifier's or one numbered before identifiers, is never asked again.
yq -r '.jobs.assign.steps[] | select(.name == "Check the landed change identifier") | .run' "$numbering" > "$work/landed.sh"
[ -s "$work/landed.sh" ] || fail "release-number.yml has no step checking the landed change identifier"
# landed_before_token <workflow>: exactly one landed check and exactly one App token step in the assign job, the check
# first. The workflow is read as JSON (yq -o=json) and ordered with jq.
landed_before_token() {
  yq -o=json '.jobs.assign.steps' "$1" | jq -e '
    [to_entries[] | select(.value.name == "Check the landed change identifier") | .key] as $check |
    [to_entries[] | select((.value.uses // "") | startswith("actions/create-github-app-token@")) | .key] as $token |
    ($check | length) == 1 and ($token | length) == 1 and $check[0] < $token[0]' > /dev/null
}
landed_before_token "$numbering" || fail "the landed check does not come, once, before the one write token"
# The negative control: the same workflow with the two steps swapped fails the same check.
yq -o=json '.' "$numbering" | jq '
  .jobs.assign.steps as $s |
  ([$s | to_entries[] | select(.value.name == "Check the landed change identifier") | .key][0]) as $c |
  ([$s | to_entries[] | select((.value.uses // "") | startswith("actions/create-github-app-token@")) | .key][0]) as $t |
  .jobs.assign.steps[$c] = $s[$t] | .jobs.assign.steps[$t] = $s[$c]' > "$work/reversed.json"
! landed_before_token "$work/reversed.json" || fail "the landed check's ordering test passes a workflow with the write token first"
repo="$work/landed-check"
git init -q -b working "$repo"; identity "$repo"
props 0.2
tools_into "$repo"
jq -n --arg p "$product" '{product: $p}' > "$repo/eng/release-versions-import.json"
validate_shim "$repo" "$(cat <<'PY'
import os


class Reader:
    def __init__(self, owner, name):
        open(os.environ["LANDED_LOG"], "a").write(f"reader {owner}/{name}\n")


def landed_change(github, before, sha):
    open(os.environ["LANDED_LOG"], "a").write(f"landed {before} {sha}\n")
    answer = os.environ["LANDED"]
    if answer == "unreadable":
        raise Unreadable("could not read the pull requests of the commit from GitHub: HTTP 502")
    if answer.startswith("ok:"):
        _, number, change, run, attempt, gate = answer.split(":")
        return (int(number), change, {"run": int(run), "attempt": int(attempt), "gate_job": int(gate)}), []
    return None, [answer]
PY
)"
commit landed-start > /dev/null
base=$(git -C "$repo" rev-parse HEAD)
new_registry '{"0.2": 70}' "$base"
landed_step() { # landed_step <commit> <evidence answer>: the step for the push of <commit> onto its first parent
  : > "$work/landed.log"; : > "$work/summary"; mkdir -p "$work/runner"
  git -C "$repo" checkout -q --detach "$1"
  local status=0
  (cd "$repo" && env -u BASH_ENV GH_TOKEN=read REGISTRY="$registry" BEFORE="$(git rev-parse "$1^1")" LANDED="$2" \
    LANDED_LOG="$work/landed.log" GITHUB_SHA="$1" GITHUB_REPOSITORY=denice-aios/denice \
    RUNNER_TEMP="$work/runner" GITHUB_STEP_SUMMARY="$work/summary" bash -e "$work/landed.sh") || status=$?
  git -C "$repo" switch -q working
  return "$status"
}
earlier=$(integrate earlier); tip=$(git -C "$repo" rev-parse working)
assign "$earlier" "$tip" 601 1 > /dev/null
landed_step "$earlier" "never asked" > /dev/null || fail "landed: the step refused a commit already numbered"
[ ! -s "$work/landed.log" ] || fail "landed: a number already given needed new evidence: $(cat "$work/landed.log")"
n=$(integrate n); tip=$n
a_n=$(basename "$(git -C "$repo" diff --name-only "$n^1" "$n" -- docs/changes/)" .json)
[[ $a_n =~ ^[0-9a-f]{64}$ ]] || fail "landed: N adds no change record"
for answer in "GitHub associates 0 merged pull requests with $n, not one." "GitHub associates 2 merged pull requests with $n, not one." \
  "pull request #482 merged into repository 1502684422, not this repository (1440253693)." \
  "0 merge-queue CI runs tested ${n:0:12}, not one." \
  "gate job 163539859728 of run 52824853436 attempt 1 is completed with conclusion skipped, not a success." \
  "the change adds docs/changes/$a_n.json, but pull request #482 needs docs/changes/$(printf other | shasum -a 256 | cut -c1-64).json" unreadable; do
  refused "landed: the step with '$answer'" 1 landed_step "$n" "$answer"
  grep -qx "landed $(git -C "$repo" rev-parse "$n^1") $n" "$work/landed.log" || fail "landed: the check was not asked: $(cat "$work/landed.log")"
  [ "$answer" = unreadable ] && grep -q "could not be checked" "$work/err" || grep -qF "${answer:0:40}" "$work/err" \
    || fail "landed: the step's refusal does not say why: $(cat "$work/err")"
done
out=$(landed_step "$n" "ok:482:$a_n:52824853436:1:163539859728") || fail "landed: a proven integration was refused"
grep -qx "pull_request=482" "$work/summary" && grep -qx "change=$a_n" "$work/summary" && grep -qx "queue_run=52824853436" "$work/summary" \
  && grep -qx "queue_attempt=1" "$work/summary" && grep -qx "gate_job=163539859728" "$work/summary" \
  || fail "landed: the job's evidence: $(cat "$work/summary")"
out=$(assign "$n" "$tip" 602 1)
[ "$(value height "$out")" = 71 ] && [ "$(record_at assignments/0.2/71.json | jq -r .change)" = "$a_n" ] \
  || fail "landed: the proven integration's number and identifier: $out"
landed_step "$n" "never asked" > /dev/null || fail "landed: the retry of an assigned identifier was refused"
[ ! -s "$work/landed.log" ] || fail "landed: a retry needed new evidence: $(cat "$work/landed.log")"
ok "the writer checks each new integration's landed identifier before its write token: unproven, unreadable, two or no pull requests, another repository and another record fail with nothing written; assigned numbers and retries need no new evidence"

# --- inventory begin
# The inventory (read only): every ordinary assignment, imported ones included, with its receipt, the revision read and
# the migration, before and after the migration and after a new append; an explicit earlier revision gives that
# revision's answer; a malformed or foreign revision, a history that does not hold up and an unreadable registry are
# refused with nothing printed; nothing is ever written, and every earlier answer stands.
repo="$work/inventory"
git init -q -b working "$repo"; identity "$repo"
props 0.2
tools_into "$repo"
commit inventory-start > /dev/null
v39=$(integrate_legacy v39); v40=$(integrate_legacy v40); v48=$(integrate_legacy v48)
registry="$work/inventory-registry.git"
git init -q --bare -b release-versions "$registry"
BASE=$v48 import_file "$work/inventory-import.json" "39:$v39:301" "40:$v40:302" "48:$v48:303"
import_into "$work/inventory-import.json" > /dev/null || fail "inventory: the import"
imported=$(head_of)
inventory() { (cd "$repo" && "$script" inventory "$registry" "$product" "$@"); }
read_only() { # read_only <output file> [revision]: the inventory, which must not write
  local out=$1 before; shift
  before=$(head_of)
  inventory "$@" > "$out" 2> "$work/inventory.err" || fail "inventory $*: $(cat "$work/inventory.err")"
  [ "$(head_of)" = "$before" ] || fail "inventory $* wrote to the registry"
}
read_only "$work/inv-import.json"
jq -e --arg p "$product" --arg r "$imported" --arg c39 "$(git -C "$repo" rev-parse "$v39^2")" '
  .format == 1 and .product == $p and .revision == $r and .tip == $r and .migration == null and
  .start.series == {"0.2": 49} and .start.imported == {"0.2": [39, 40, 48]} and
  ([.assignments[].patch] == [39, 40, 48]) and all(.assignments[]; .imported and .receipt == $r and (.migrated | not)
    and .change == null and .series == "0.2") and .assignments[0].carried == $c39' "$work/inv-import.json" > /dev/null \
  || fail "inventory: the imported registry: $(cat "$work/inv-import.json")"
# Two ordinary assignments, 49 and 50 (41 to 47 never issued: a gap the inventory reports as it is), each with the
# registry commit that added its file.
a49=$(integrate v49); a50=$(integrate v50); tip=$(git -C "$repo" rev-parse working)
assign "$a49" "$tip" 304 1 > /dev/null; assign "$a50" "$tip" 305 1 > /dev/null
pre=$(head_of)
read_only "$work/inv-pre.json"
r49=$(git -C "$registry" log --format=%H --diff-filter=A release-versions -- assignments/0.2/49.json)
jq -e --arg r "$pre" --arg a49 "$a49" --arg r49 "$r49" --arg imp "$imported" '
  .revision == $r and .migration == null and [.assignments[].patch] == [39, 40, 48, 49, 50] and
  ([.assignments[] | select(.patch == 49)][0] | .commit == $a49 and .receipt == $r49 and (.imported | not) and .carried == null
    and .run == "304" and .attempt == "1") and ([.assignments[] | select(.patch < 49) | .receipt] | unique) == [$imp]' \
  "$work/inv-pre.json" > /dev/null || fail "inventory: before the migration: $(cat "$work/inv-pre.json")"
lookups() { local c; for c in "$v39" "$v40" "$v48" "$a49" "$a50"; do lookup "$c"; done; }
answers_before=$(lookups)
# The migration: the same assignments, each now one of its entries with the receipt kept, and the migration named.
migrate > /dev/null
post=$(head_of)
read_only "$work/inv-post.json"
jq -e --slurpfile pre "$work/inv-pre.json" --arg r "$post" --arg from "$pre" '
  .revision == $r and .migration == {revision: $r, migrated_from: $from} and
  ([.assignments[] | del(.migrated)] == [$pre[0].assignments[] | del(.migrated)]) and all(.assignments[]; .migrated)' \
  "$work/inv-post.json" > /dev/null || fail "inventory: after the migration: $(cat "$work/inv-post.json")"
# A new append after the migration, with its change identifier: its receipt is the commit whose versions.json first
# held it, and it is no migrated entry.
n=$(integrate inv-n); a_n=$(added_by "$n"); tip=$(git -C "$repo" rev-parse working)
assign "$n" "$tip" 306 1 > /dev/null
appended=$(head_of)
read_only "$work/inv-new.json"
jq -e --slurpfile post "$work/inv-post.json" --arg r "$appended" --arg n "$n" --arg a "$a_n" --arg from "$pre" --arg m "$post" '
  .revision == $r and .tip == $r and .migration == {revision: $m, migrated_from: $from} and
  .assignments[:5] == $post[0].assignments and (.assignments | length) == 6 and
  (.assignments[5] | .patch == 51 and .commit == $n and .change == $a and .receipt == $r and (.migrated | not) and (.imported | not))' \
  "$work/inv-new.json" > /dev/null || fail "inventory: after a new append: $(cat "$work/inv-new.json")"
# An emergency's record is no ordinary assignment: left out.
snapshot=$(head_of)
editor
jq --arg c "$v48" --arg t "$(git -C "$repo" rev-parse "$v48^{tree}")" --arg p "$product" '.entries += [{path:
  "assignments/0.2/52.json", record: {product: $p, series: "0.2", patch: 52, commit: $c, tree: $t, predecessor: $c,
  run: "307", attempt: "1", kind: "emergency", branch: "main"}}]' "$edit/versions.json" > "$edit/versions.next" \
  && mv "$edit/versions.next" "$edit/versions.json"
git -C "$edit" add versions.json; git -C "$edit" commit -q -m "an emergency"; git -C "$edit" push -q origin release-versions
read_only "$work/inv-emergency.json"
jq -e '[.assignments[].patch] == [39, 40, 48, 49, 50, 51]' "$work/inv-emergency.json" > /dev/null \
  || fail "inventory: an emergency was listed: $(cat "$work/inv-emergency.json")"
restore
# Explicit earlier revisions: each gives exactly that revision's answer, with the branch's current tip.
for pair in "$imported inv-import" "$pre inv-pre" "$post inv-post" "$appended inv-new"; do
  read -r revision name <<< "$pair"
  read_only "$work/inv-at.json" "$revision"
  [ "$(jq -c 'del(.tip)' "$work/inv-at.json")" = "$(jq -c 'del(.tip)' "$work/$name.json")" ] && [ "$(jq -r .tip "$work/inv-at.json")" = "$appended" ] \
    || fail "inventory at $revision: $(cat "$work/inv-at.json")"
done
# Refused, with nothing printed and nothing written: a malformed revision, one the registry does not hold, one off its
# branch, a history that does not hold up, an unreadable registry, another product.
editor; git -C "$edit" switch -q -c side; echo side > "$edit/side.txt"; git -C "$edit" add side.txt
git -C "$edit" commit -q -m side; side=$(git -C "$edit" rev-parse HEAD); git -C "$edit" push -q origin side
for case in "a short revision|${appended:0:12}|is not a full commit id" "a revision the registry lacks|$(printf 'e%.0s' {1..40})|has no commit" \
  "a revision the registry holds off its branch|$side|is not on its release-versions branch"; do
  IFS='|' read -r what revision reason <<< "$case"
  refused "inventory: $what" 1 inventory "$revision"
  [ ! -s "$work/out" ] && grep -q "$reason" "$work/err" || fail "inventory: $what: $(cat "$work/out") $(cat "$work/err")"
done
git -C "$registry" cat-file -e "$side^{commit}" || fail "inventory: the side commit is not in the registry, so the off-branch case tests nothing"
! git -C "$registry" cat-file -e "$(printf 'e%.0s' {1..40})^{commit}" 2> /dev/null || fail "inventory: the missing revision exists"
git -C "$registry" update-ref -d refs/heads/side
snapshot=$(head_of)
editor
jq '.entries[3].record.run = "999"' "$edit/versions.json" > "$edit/versions.next" && mv "$edit/versions.next" "$edit/versions.json"
git -C "$edit" add versions.json; git -C "$edit" commit -q -m "rewrite 49"; git -C "$edit" push -q origin release-versions
refused "inventory: a rewritten migrated entry" 1 inventory
[ ! -s "$work/out" ] && grep -qF "versions.json does not hold exactly the records and start of $pre, each with its receipt" "$work/err" \
  || fail "inventory: the rewritten migrated entry: $(cat "$work/err")"
restore
# An entry appended after the migration, edited in a later revision: the append-only check refuses it.
snapshot=$(head_of)
editor
jq '.entries[5].record.run = "999"' "$edit/versions.json" > "$edit/versions.next" && mv "$edit/versions.next" "$edit/versions.json"
git -C "$edit" add versions.json; git -C "$edit" commit -q -m "rewrite 51"; git -C "$edit" push -q origin release-versions
edited=$(head_of)
refused "inventory: an edited appended entry" 1 inventory
[ ! -s "$work/out" ] && grep -qF "the registry revision $edited changes, removes or reorders an earlier entry of versions.json" "$work/err" \
  || fail "inventory: the edited appended entry: $(cat "$work/err")"
restore
refused "inventory: an unreadable registry" 1 bash -c 'cd "$1" && "$2" inventory "$3" "$4"' _ "$repo" "$script" "$work/no-such-registry.git" "$product"
[ ! -s "$work/out" ] && grep -q "cannot read the registry" "$work/err" || fail "inventory: the unreadable registry: $(cat "$work/err")"
refused "inventory: another product" 1 bash -c 'cd "$1" && "$2" inventory "$3" "$4"' _ "$repo" "$script" "$registry" "$second_product"
[ ! -s "$work/out" ] || fail "inventory: another product printed $(cat "$work/out")"
[ "$(lookups)" = "$answers_before" ] || fail "inventory: an earlier answer changed"
ok "the inventory lists every ordinary assignment, imported ones included, with its receipt, the revision and the migration, before and after the migration and after a new append; an earlier revision gives its own answer; a malformed or foreign revision, a rewritten history, an unreadable registry and another product are refused with nothing printed; nothing is written and every answer stands"
# --- inventory end

# Merge order across a synchronization (#319: "Process the landed order even when jobs finish backward. Save only if
# the history has not advanced. On conflict reload and verify the predecessor."), on a migrated registry and the urgent
# fix's own back-merge fixture: w1 takes 49 and is promoted to main, where the urgent fix E takes 50. On working, A lands,
# then S, the queue's merge of eng/backmerge.sh's back-merge of E carried down main -> dev -> fast -> working, then B.
# S's and B's jobs run before A's: each waits (exit 75) with the registry's tip unchanged, since its predecessor holds
# no number yet. Then A takes 51, S carries E's 50 with no number of its own, and B takes 52, S and B each racing a
# second attempt of its own job that saves first (the loser reads again and answers the winner's record); a retry of
# each returns its original number and receipt and writes nothing.
repo="$work/merge-order-sync"
git init -q -b working "$repo"; identity "$repo"
printf '%s\n' eng/release-versions-import.json eng/work/ >> "$repo/.git/info/exclude"
props 0.9
tools_into "$repo"
commit order-start > /dev/null
base=$(git -C "$repo" rev-parse HEAD)
for branch in fast dev main; do git -C "$repo" branch "$branch"; done
cp "$here/release-versions-import.json" "$repo/eng/"   # the product, for the workflow steps; never committed
new_registry '{"0.9": 49}' "$base"
w1=$(integrate w1); publish
[ "$(value height "$(assign "$w1" refs/remotes/origin/working 301 1)")" = 49 ] || fail "merge order: w1 did not take 49"
fast1=$(merge_into fast "$w1" "Merge pull request #2 from x"); dev1=$(merge_into dev "$fast1" "Merge pull request #3 from x")
main1=$(merge_into main "$dev1" "Merge pull request #4 from x")
fix_branch fix1 main
emergency_fix=$(merge_into main fix1 "Merge pull request #5 from x"); publish
[ "$(cd "$repo" && "$script" classify "$emergency_fix" main "$main1")" = urgent-fix ] || fail "merge order: E is not shaped as an urgent fix"
[ "$(value height "$(for_urgent emergency "$emergency_fix" refs/remotes/origin/main 302 1)")" = 50 ] || fail "merge order: E did not take 50"
migrate > /dev/null
versions > /dev/null || fail "merge order: the registry was not migrated"
b1=$(back_merge dev "$emergency_fix"); q1=$(merge_into dev "$b1" "Merge pull request #8 from x")
b2=$(back_merge fast "$q1"); q2=$(merge_into fast "$b2" "Merge pull request #9 from x"); publish
order_a=$(integrate A)
b3=$(back_merge working "$q2"); order_s=$(merge_into working "$b3" "Merge pull request #10 from x")
order_b=$(integrate B); publish
[ "$(git -C "$repo" rev-list --reverse --first-parent "$w1..working" | tr '\n' ' ')" = "$order_a $order_s $order_b " ] \
  || fail "merge order: working's first-parent line is not A, S, B"
[ "$(cd "$repo" && "$script" classify "$order_s" working "$order_a")" = sync ] || fail "merge order: S is not shaped as a synchronization"
# Both jobs that run ahead of A wait and save nothing.
refused "merge order: S before A holds its number" 75 assign "$order_s" refs/remotes/origin/working 303 1
grep -q "waiting for" "$work/err" || fail "merge order: S did not say it waits: $(cat "$work/err")"
refused "merge order: B before A and S hold theirs" 75 assign "$order_b" refs/remotes/origin/working 304 1
grep -q "waiting for" "$work/err" || fail "merge order: B did not say it waits: $(cat "$work/err")"
[ "$(versions | jq --arg s "synced/$order_s.json" '[.entries[] | select(.path == $s)] | length')" = 0 ] \
  || fail "merge order: S's synchronization was saved before A's number"
# Then in merge order: A 51, S carrying E's 50 and no number, B 52.
out=$(assign "$order_a" refs/remotes/origin/working 305 1)
order_a_receipt=$(value registry "$out")
[ "$(value major_minor "$out").$(value height "$out")" = 0.9.51 ] && [ "$order_a_receipt" = "$(head_of)" ] || fail "merge order: A: $out"
entries=$(versions | jq '.entries | length')
rm -f "$work/before-push.done"
echo "cd '$repo' && '$script' assign '$registry' $product $order_s refs/remotes/origin/working 306 2" > "$work/before-push"
out=$(assign "$order_s" refs/remotes/origin/working 306 1)
[ -f "$work/before-push.done" ] || fail "merge order: S's second attempt did not race the first"
[ "$(record_at "synced/$order_s.json" | jq -r .attempt)" = 2 ] || fail "merge order: S's record is not the winning attempt's"
order_s_receipt=$(value registry "$out")
[ "$(value height "$out")" = 50 ] && [ "$(value synced "$out")" = "$order_s" ] && [ "$order_s_receipt" = "$(head_of)" ] \
  && [ "$(versions | jq '.entries | length')" = $((entries + 1)) ] \
  && [ "$(record_at "synced/$order_s.json" | jq -r .record)" = assignments/0.9/50.json ] \
  && [ "$(versions | jq --arg c "$order_s" '[.entries[] | select(.record.commit == $c and (.record.patch != null))] | length')" = 0 ] \
  || fail "merge order: S does not carry E's 50 alone: $out"
rm -f "$work/before-push.done"
echo "cd '$repo' && '$script' assign '$registry' $product $order_b refs/remotes/origin/working 307 2" > "$work/before-push"
out=$(assign "$order_b" refs/remotes/origin/working 307 1)
[ -f "$work/before-push.done" ] || fail "merge order: B's second attempt did not race the first"
order_b_receipt=$(value registry "$out")
[ "$(value major_minor "$out").$(value height "$out")" = 0.9.52 ] && [ "$order_b_receipt" = "$(head_of)" ] \
  && [ "$(record_at assignments/0.9/52.json | jq -r '.commit + " " + .attempt')" = "$order_b 2" ] \
  && [ "$(versions | jq --arg c "$order_b" '[.entries[] | select(.record.commit == $c)] | length')" = 1 ] \
  && [ "$(versions | jq '[.entries[] | select(.path | startswith("assignments/0.9/53"))] | length')" = 0 ] \
  || fail "merge order: B: $out"
# Retries in merge order: the original number and receipt, nothing written.
before=$(head_of)
for pair in "$order_a 51 $order_a_receipt 305" "$order_s 50 $order_s_receipt 306" "$order_b 52 $order_b_receipt 307"; do
  read -r commit height receipt run <<< "$pair"
  out=$(assign "$commit" refs/remotes/origin/working "$run" 2)
  [ "$(value height "$out")" = "$height" ] && [ "$(value registry "$out")" = "$receipt" ] && [ "$(head_of)" = "$before" ] \
    && [ "$(value height "$(lookup "$commit")")" = "$height" ] && [ "$(value registry "$(lookup "$commit")")" = "$receipt" ] \
    || fail "merge order: a retry of $commit: $out"
done
ok "merge order across a synchronization: S and B wait for A with the registry unchanged; then A 51, S carrying 50, B 52, each once when two attempts race, and kept on retry"

# A back-merge that adds only a change record to a pure synchronization (#319: back-merges carry their assignment
# without creating a second delivery): a second urgent fix E2 takes 53 on main and is carried down to working. Its
# back-merge's pull request with one commit adding a record on top is refused by the pull request check
# (validate.py record_only_return, through the allocator's own carry) and by the writer, with nothing written; so is a
# branch that adds the record first and merges the fix back after it (the reversed order). The same back-merge bringing
# new work as well as its record is new work, in either order: no refusal, and they take 54 (record first) and 55
# (record last). With the registry unreadable, the check shows nothing, so no synchronization is exempt from its record
# (pure_synchronization).
fix_branch fix2 main
emergency_fix2=$(merge_into main fix2 "Merge pull request #11 from x"); publish
[ "$(value height "$(for_urgent emergency "$emergency_fix2" refs/remotes/origin/main 308 1)")" = 53 ] || fail "record-only return: E2 did not take 53"
b4=$(back_merge dev "$emergency_fix2"); q4=$(merge_into dev "$b4" "Merge pull request #12 from x")
b5=$(back_merge fast "$q4"); q5=$(merge_into fast "$b5" "Merge pull request #13 from x"); publish
b6=$(back_merge working "$q5")
record_only() { # record_only <pull request head> [registry] [product]: the pull request check's record_only_return problems,
  # one per line, then whether it is a pure synchronization, given the registry and product (these unless named)
  (cd "$repo" && python3 -IB - "$here/work" "$1" "${2:-$registry}" "${3-$product}" <<'PY'
import os, sys
sys.path.insert(0, sys.argv[1])
import validate
validate.checkout = os.getcwd()
print("\n".join(validate.record_only_return(sys.argv[2], "working", "-", sys.argv[3], sys.argv[4])))
print("pure" if validate.pure_synchronization(sys.argv[2], "working", "-", sys.argv[3], sys.argv[4]) else "not pure")
PY
  )
}
[ "$(record_only "$b6")" = "$(printf '\npure')" ] || fail "record-only return: the plain back-merge is not a pure synchronization: $(record_only "$b6")"
kept=$(git -C "$repo" rev-parse working)
git -C "$repo" switch -q -c record-only "$b6"; record_for record-only > /dev/null
git -C "$repo" add -A; git -C "$repo" commit -q -m "record-only's change record"; git -C "$repo" switch -q working
record_head=$(git -C "$repo" rev-parse record-only)
found=$(record_only "$record_head")
grep -q "is a pure synchronization of an urgent fix but for the change record it adds" <<< "$found" && grep -qx "not pure" <<< "$found" \
  || fail "record-only return: the pull request check did not refuse it: $found"
record_merge=$(merge_into working "$record_head" "Merge pull request #14 from x"); publish
refused "record-only return: the writer" 1 assign "$record_merge" refs/remotes/origin/working 309 1
grep -q "pure synchronization of an urgent fix but for the change record it adds" "$work/err" \
  || fail "record-only return: the writer refused it for another reason: $(cat "$work/err")"
first_refusal=$(cat "$work/err")
# A retry of the refused job (the run's second attempt) is refused the same way, with nothing written.
refused "record-only return: the writer's retry" 1 assign "$record_merge" refs/remotes/origin/working 309 2
[ "$(cat "$work/err")" = "$first_refusal" ] || fail "record-only return: the retry refused differently: $(cat "$work/err")"
# One refusal: the writer's message after the commit is the pull request check's after the commit.
[ "$(sed -n "s/^release-versions.sh: $record_merge //p" "$work/err")" = "$(head -1 <<< "$found" | sed 's/^[0-9a-f]\{12\} //')" ] \
  || fail "record-only return: the writer and the pull request check refuse with different messages: $(cat "$work/err") / $found"
git -C "$repo" reset -q --hard "$kept"; publish
# The reversed order: the record first, then the fix merged back onto the branch. Refused the same way.
git -C "$repo" switch -q -c reversed-record "$kept"; record_for reversed-record > /dev/null
git -C "$repo" add -A; git -C "$repo" commit -q -m "reversed-record's change record"
git -C "$repo" merge -q --no-ff -m "Merge the urgent fix back" "$q5"; git -C "$repo" switch -q working
reversed_head=$(git -C "$repo" rev-parse reversed-record)
found=$(record_only "$reversed_head")
grep -q "is a pure synchronization of an urgent fix but for the change record it adds" <<< "$found" && grep -qx "not pure" <<< "$found" \
  || fail "record-only return: the pull request check did not refuse the record-first order: $found"
reversed_merge=$(merge_into working "$reversed_head" "Merge pull request #16 from x"); publish
refused "record-only return: the writer, record first" 1 assign "$reversed_merge" refs/remotes/origin/working 311 1
grep -q "pure synchronization of an urgent fix but for the change record it adds" "$work/err" \
  || fail "record-only return: the writer refused the record-first order for another reason: $(cat "$work/err")"
git -C "$repo" reset -q --hard "$kept"; publish
# With the registry unreadable, nothing is shown: the plain back-merge is not exempt, and nothing is refused as one.
[ "$(record_only "$b6" "$work/no-such-registry.git")" = "$(printf '\nnot pure')" ] \
  || fail "record-only return: an unreadable registry exempted or refused: $(record_only "$b6" "$work/no-such-registry.git")"
[ "$(record_only "$record_head" "$work/no-such-registry.git")" = "$(printf '\nnot pure')" ] \
  || fail "record-only return: an unreadable registry refused: $(record_only "$record_head" "$work/no-such-registry.git")"
# Product metadata that is wrong or unreadable (a product file edited, emptied or gone) proves nothing: carry reads the
# registry only for the product it names, so the plain back-merge is no synchronization exempt from its record and the
# record-only head is not refused by the pull request check; the writer, whatever product it is given, writes nothing
# but the fix's own carry: with another product it refuses the synchronization itself, and it refused the record-only
# return above with this one, so an urgent fix's return never takes a number of its own.
for wrong in another-product "" "$product-x"; do
  [ "$(record_only "$b6" "$registry" "$wrong")" = "$(printf '\nnot pure')" ] \
    || fail "record-only return: the product '$wrong' exempted the plain back-merge: $(record_only "$b6" "$registry" "$wrong")"
  [ "$(record_only "$record_head" "$registry" "$wrong")" = "$(printf '\nnot pure')" ] \
    || fail "record-only return: the product '$wrong' refused the record-only head: $(record_only "$record_head" "$registry" "$wrong")"
done
refused "record-only return: the writer of the synchronization with another product" 1 bash -c 'cd "$1" && "$2" assign "$3" another-product "$4" refs/remotes/origin/working 313 1' \
  _ "$repo" "$script" "$registry" "$order_s"
refused "record-only return: the carry check with another product" 1 bash -c 'cd "$1" && "$2" carry "$3" another-product "$4" working "$5"' \
  _ "$repo" "$script" "$registry" "$order_s" "$order_a"
grep -qE "is not a valid (start|history) for another-product" "$work/err" || fail "record-only return: another product refused for another reason: $(cat "$work/err")"
# New work with its record, then the fix merged back (record first): no refusal, the next number.
git -C "$repo" switch -q -c reversed-work "$kept"; record_for reversed-work > /dev/null; commit reversed-work-a > /dev/null
git -C "$repo" merge -q --no-ff -m "Merge the urgent fix back" "$q5"; git -C "$repo" switch -q working
reversed_work=$(git -C "$repo" rev-parse reversed-work)
[ "$(record_only "$reversed_work")" = "$(printf '\nnot pure')" ] || fail "record-only return: new work, record first, was refused: $(record_only "$reversed_work")"
reversed_work_merge=$(merge_into working "$reversed_work" "Merge pull request #17 from x"); publish
[ "$(value height "$(assign "$reversed_work_merge" refs/remotes/origin/working 312 1)")" = 54 ] \
  || fail "record-only return: new work, record first, did not take 54"
# New work on the back-merge, with its record on top: no refusal, the next number.
git -C "$repo" switch -q -c return-work "$b6"; commit return-work-a > /dev/null; record_for return-work > /dev/null
commit return-work-b > /dev/null; git -C "$repo" switch -q working
work_head=$(git -C "$repo" rev-parse return-work)
[ "$(record_only "$work_head")" = "$(printf '\nnot pure')" ] || fail "record-only return: new work was refused: $(record_only "$work_head")"
work_merge=$(merge_into working "$work_head" "Merge pull request #15 from x"); publish
[ "$(value height "$(assign "$work_merge" refs/remotes/origin/working 310 1)")" = 55 ] || fail "record-only return: the back-merge with new work did not take 55"
ok "a back-merge adding only a change record to a pure synchronization is refused by the pull request check and the writer, the record first or last; with new work it takes 54 and 55; an unreadable registry or wrong product metadata exempts nothing, refuses nothing and numbers nothing"
