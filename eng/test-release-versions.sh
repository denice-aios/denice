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

repo="$work/product"
git init -q -b working "$repo"; identity "$repo"
props() { mkdir -p "$repo/eng"; printf '<Project>\n  <PropertyGroup>\n    <DeniceMajorMinor>%s</DeniceMajorMinor>\n  </PropertyGroup>\n</Project>\n' "$1" > "$repo/eng/version.props"; }
commit() { echo "$1" > "$repo/$1.txt"; git -C "$repo" add -A; git -C "$repo" commit -q -m "$1"; git -C "$repo" rev-parse HEAD; }
# integrate <name> [from]: a feature branch with two commits (from working's tip, or the given commit), merged into working (its first parent is the previous tip).
integrate() {
  git -C "$repo" switch -q -c "$1" "${2:-working}"
  commit "$1-a" > /dev/null; commit "$1-b" > /dev/null
  git -C "$repo" switch -q working
  git -C "$repo" merge -q --no-ff -m "merge $1" "$1"
  git -C "$repo" rev-parse HEAD
}
props 0.2
cp "$here/compute-build-id.sh" "$here/release-versions.sh" "$repo/eng/"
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
props 0.3; git -C "$repo" add -A; git -C "$repo" commit -q -m "0.3"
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
# Exercise the real lookup with the queue file first and the permanent version last.
yq -r '.runs.steps[] | select(.id == "find") | .run' "$here/../.github/actions/ci-version-file/action.yml" > "$work/find.sh"
mkdir -p "$work/find/bin"
cat > "$work/find/bin/gh" <<'GH'
#!/usr/bin/env bash
set -eu
case "$*" in
  *actions/artifacts*) jq -nc --argjson count "$COUNT" '[{artifacts:[range(1;$count+1) | {expired:false,created_at:.,workflow_run:{id:.,head_repository_id:1}}]}]' ;;
  *actions/runs/*)
    event=push branch=working sha=$PR_HEAD
    case "$2" in
      */1) event=merge_group ;;
      */2) event=pull_request ;;
      */3) sha=wrong ;;
      */4) branch=feature ;;
    esac
    jq -nc --arg path "$WORKFLOW" --arg event "$event" --arg sha "$sha" --arg branch "$branch" \
      '{path:$path,event:$event,head_sha:$sha,head_branch:$branch}' ;;
  *tags\?*|*releases\?*) echo '[[]]' ;;
  'run download '*)
    dest="${!#}"
    mkdir -p "$dest"
    jq -nc --argjson id "$3" --arg hash "${PR_HEAD:0:7}" '{major_minor:"0.2",height:(if $id==5 then 42 else 41 end),hash:$hash}' > "$dest/version.json" ;;
  *) exit 2 ;;
esac
GH
chmod +x "$work/find/bin/gh"
find_promotion() {
  env PATH="$work/find/bin:$PATH" COUNT="$1" WORKFLOW=.github/workflows/ci.yml REGISTRY="$registry" REPOSITORY=example/product \
    REPOSITORY_ID=1 PR_HEAD="$b" BEFORE="" GITHUB_EVENT_NAME=pull_request VERSION_PREFIX=version- DENICE_RELEASE_BRANCH=fast \
    RUNNER_TEMP="$work/find" GITHUB_OUTPUT="$work/find/output" GITHUB_STEP_SUMMARY="$work/find/summary" bash "$work/find.sh"
}
found_file="$work/find/ci-version-file/version.json"
find_promotion 5 || fail "promotion file lookup"
[ "$(jq .height "$found_file")" = 42 ] || fail "promotion used a temporary version"
find_promotion 4 || fail "lookup without a working push"
[ ! -e "$found_file" ] || fail "promotion kept a temporary version"
gated pull_request refs/pull/16/merge fast "$b" "$found_file" > /dev/null || fail "registry recovery"
[ "$(jq .height "$found_file")" = 42 ] || fail "registry recovery used a temporary version"
ok "promotion ignores temporary versions before and after the working push saves its file"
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
  # A version file that is there is used as it is: the registry is not contacted (here it is unreachable).
  gated pull_request refs/pull/16/merge "$target" "$b" "$work/gated-$target-pull_request.json" "$work/no-registry.git" > /dev/null 2>&1 \
    || fail "a pull request aimed at $target with its version file contacted the registry"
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
cp "$here/compute-build-id.sh" "$here/release-versions.sh" "$repo/eng/"
commit migration-start > /dev/null
p39=$(integrate i39); p40=$(integrate i40); p48=$(integrate i48)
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
# holding up, each version's hash is its commit's, and the next integration takes the first patch.
o2=$(integrate o2); o3=$(integrate o3); o4=$(integrate o4)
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
cp "$here/compute-build-id.sh" "$here/release-versions.sh" "$repo/eng/"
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
record_at() { git -C "$registry" show "release-versions:$1"; }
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
git -C "$repo" switch -q -c minor working; props 0.10; git -C "$repo" add -A; git -C "$repo" commit -q -m minor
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
# stand-in that logs its arguments: a verified promotion and a synchronization are green and write nothing; a promotion
# that fails source, and an urgent fix without its proof, are red and write nothing; a verified urgent fix on main takes
# the next number of main's series (0.9: 53, from the same counter, though working is on 0.10).
yq -r '.jobs.assign.steps[] | select(.name | test("^Verify the push")) | .run' "$numbering" > "$work/trusted.sh"
[ -s "$work/trusted.sh" ] || fail "release-number.yml has no step verifying pushes to main, dev and fast"
mkdir -p "$repo/eng/work"
printf '%s\n' 'import os, sys' 'open(os.environ["ARRIVAL_LOG"], "a").write(" ".join(sys.argv[1:]) + "\n")' \
  'sys.exit(int(os.environ["ARRIVAL"]))' > "$repo/eng/work/validate.py"
trusted() { # trusted <branch> <commit> <evidence exit code>
  : > "$work/arrival.log"; : > "$work/summary"
  (cd "$repo" && env -u BASH_ENV GH_TOKEN=read APP_TOKEN=write REGISTRY="$registry" SHA="$2" BRANCH="$1" ARRIVAL="$3" \
    ARRIVAL_LOG="$work/arrival.log" GITHUB_SHA="$(git rev-parse HEAD)" GITHUB_REF=refs/heads/working GITHUB_RUN_ID=7003 \
    GITHUB_RUN_ATTEMPT=1 RUNNER_TEMP="$work/runner" GITHUB_STEP_SUMMARY="$work/summary" bash -e "$work/trusted.sh")
}
out=$(trusted fast "$fast4" 0) || fail "a verified promotion turned the trusted job red"
grep -qx -- "arrival --branch fast --sha $fast4 --kind promotion" "$work/arrival.log" \
  && grep -q "is a promotion of 0.10.0: it takes no number here" <<< "$out" || fail "the promotion's no-op: $out $(cat "$work/arrival.log")"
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
ok "the trusted job: promotions and synchronizations are verified no-ops, a verified urgent fix takes 0.9.53, anything unproven fails"

# A promotion that fails source fails for every reason, with urgent fixes' records in the registry, and never waits for
# or becomes an emergency: another source branch, more than one carrying integration, a changed record, an unreachable
# registry. An urgent fix's shape with no record waits (75), and a bare push to main fails as a promotion.
git -C "$repo" update-ref refs/remotes/origin/working "$w1"
refused "a promotion whose integration is not on its source branch" 1 for_urgent verify "$fast3" fast "$q2"
publish
x5=$(integrate x5)
git -C "$repo" switch -q -c same working; git -C "$repo" commit -q --allow-empty -m same; git -C "$repo" switch -q working
git -C "$repo" merge -q --no-ff -m "merge same" same; same=$(git -C "$repo" rev-parse HEAD); publish
assign "$x5" refs/remotes/origin/working 107 1 > /dev/null; assign "$same" refs/remotes/origin/working 108 1 > /dev/null
# $same has $x5's tree: both integrations carry it.
refused "a promotion carried by two integrations" 1 for_urgent verify "$same" fast "$x5"
grep -q "more than one assignment carries" "$work/err" || fail "two carriers were not named: $(cat "$work/err")"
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
ordinary=$(merge_into working "$(back_merge working "$fast_only")" "Merge pull request #16 from x"); publish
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
