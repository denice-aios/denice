#!/usr/bin/env bash
# Tests eng/backmerge.sh's two decisions, in a scratch repository and without the network (Tim: "automatic merged is only
# to DOWN levels."):
#   1. The chain is main -> dev -> fast -> working, one level down each; working and any other branch have none below.
#   2. Nothing missing: after a promotion up (a merge commit the lower branch never gets), and when the lower branch
#      already holds the upper commit, the back-merge stops (state=same).
#   3. Something missing: a new merge commit, the lower tip first and the upper commit second, with the merged tree and
#      a message that is not "Merge pull request #..." (the version file carries a number only through those).
#   4. A conflict names every conflicting file and makes no commit.
set -euo pipefail

here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
fail() { echo "test-backmerge.sh: FAIL $*" >&2; exit 1; }
ok() { echo "test-backmerge.sh: ok  $*"; }
value() { sed -n "s/^$1=//p" <<< "$2"; }

for pair in main:dev dev:fast fast:working; do
  [ "$("$here/backmerge.sh" lower "${pair%%:*}")" = "${pair#*:}" ] || fail "${pair%%:*} does not go down to ${pair#*:}"
done
for top in working feature; do
  if "$here/backmerge.sh" lower "$top" 2> /dev/null; then fail "$top has a branch below it"; fi
done
ok "the chain is main -> dev -> fast -> working, and nothing is below working"

export GIT_AUTHOR_NAME=test GIT_AUTHOR_EMAIL=test@example.invalid GIT_COMMITTER_NAME=test GIT_COMMITTER_EMAIL=test@example.invalid
git init -q -b lower "$work/repo"
cd "$work/repo"
commit() { printf '%s\n' "$2" > "$1"; git add "$1"; git commit -q -m "$3"; git rev-parse HEAD; }
merge() { "$here/backmerge.sh" merge "$1" "$2"; }

base="$(commit a.txt one "base")"
git checkout -q -b upper
promoted="$(git rev-parse HEAD)"
# A promotion up: the lower tip merged into upper as a merge commit, the way the merge queue merges it.
git checkout -q lower
lower_tip="$(commit b.txt lower "lower work")"
git checkout -q upper
git merge -q --no-ff --no-edit lower
promotion="$(git rev-parse HEAD)"
[ "$promotion" != "$promoted" ] || fail "the promotion made no merge commit"
[ "$(value state "$(merge "$lower_tip" "$promotion")")" = same ] || fail "a promotion up is reported as missing"
[ "$(value state "$(merge "$lower_tip" "$base")")" = same ] || fail "a commit the lower branch holds is reported as missing"
ok "nothing missing after a promotion up, or when the lower branch holds the commit: state=same"

hotfix="$(commit c.txt hotfix "hotfix on upper")"
result="$(merge "$lower_tip" "$hotfix")"
[ "$(value state "$result")" = merged ] || fail "a hotfix is not merged: $result"
made="$(value commit "$result")"
[ "$(git rev-parse "$made^1") $(git rev-parse "$made^2")" = "$lower_tip $hotfix" ] || fail "the merge's parents are not lower, upper"
[ "$(git show -s --format=%s "$made")" = "Back-merge $hotfix into $lower_tip" ] || fail "the merge message is $(git show -s --format=%s "$made")"
[ "$(git show "$made:a.txt") $(git show "$made:b.txt") $(git show "$made:c.txt")" = "one lower hotfix" ] \
  || fail "the merge's tree does not hold both sides"
[ "$(git branch --show-current) $(git rev-parse HEAD)" = "upper $hotfix" ] || fail "the merge moved a branch or the checkout"
ok "a missing hotfix becomes a new merge commit (lower, upper) with both sides' files"

git checkout -q lower
commit a.txt "lower edit" "lower edits a" > /dev/null
commit d.txt "lower d" "lower adds d" > /dev/null
lower_edit="$(git rev-parse HEAD)"
git checkout -q upper
commit a.txt "upper edit" "upper edits a" > /dev/null
upper_edit="$(commit d.txt "upper d" "upper adds d")"
result="$(merge "$lower_edit" "$upper_edit")"
[ "$(value state "$result")" = conflict ] || fail "a conflict is not reported: $result"
[ "$(value conflict "$result" | tr '\n' ' ')" = "a.txt d.txt " ] || fail "the conflicting files are $(value conflict "$result" | tr '\n' ' ')"
[ -z "$(value commit "$result")" ] || fail "a conflict made a commit"
ok "a conflict names every conflicting file (a.txt d.txt) and makes no commit"
