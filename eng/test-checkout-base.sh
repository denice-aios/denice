#!/usr/bin/env bash
# Copyright (c) Denice.ai. All rights reserved.
# Tests eng/checkout-base.sh in a scratch git repository:
#   1. A push's checkout is its own head and base.
#   2. A pull request's merge commit gives the base it was made on, also after the base branch moved on: the base a merge
#      made later is that later base, not the one the pull request event named; it is a commit of the base branch.
#   3. In a shallow clone of the merge commit (depth 1), the base is still read from the commit, should a job that checks
#      out at depth 1 use it.
#   4. A commit that is neither the head nor a merge of it fails.
#   5. A merge of the head into a commit that is not on the pull request's base branch fails when the branch is given.
# Runs in CI's version job.
set -euo pipefail

here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
fail() { echo "test-checkout-base.sh: FAIL $*" >&2; exit 1; }
ok() { echo "test-checkout-base.sh: ok  $*"; }

repo="$work/repo"
git init -q -b working "$repo"
cd "$repo"
git config user.email test@example.invalid
git config user.name test
commit() { echo "$1" > "$1.txt"; git add "$1.txt"; git commit -q -m "$1"; git rev-parse HEAD; }

first_base="$(commit base-1)"
git checkout -q -b feature
head="$(commit feature-1)"
[ "$("$here/checkout-base.sh" "$head")" = "$head" ] || fail "a push's base is not its own commit"
ok "a push's checkout is its own head and base"

# The pull request event named base-1; the base branch then moved to base-2 before the merge commit was made.
git checkout -q working
moved_base="$(commit base-2)"
git merge -q --no-ff --no-edit "$head"
merge="$(git rev-parse HEAD)"
[ "$("$here/checkout-base.sh" "$head")" = "$moved_base" ] || fail "the merge's base is not the base it was made on"
[ "$("$here/checkout-base.sh" "$head" HEAD working)" = "$moved_base" ] || fail "the merge's base is not taken as a commit of working"
[ "$moved_base" != "$first_base" ] || fail "the base did not move"
ok "a merge commit gives the base it was made on, not the one the pull request event named, and it is on the branch"

git clone -q --depth 1 "file://$repo" "$work/shallow" 2> /dev/null
cd "$work/shallow"
[ "$(git rev-parse HEAD)" = "$merge" ] || fail "the shallow clone is not of the merge"
[ "$("$here/checkout-base.sh" "$head")" = "$moved_base" ] || fail "a shallow clone's base is not read from the merge commit"
ok "a shallow clone of the merge still gives its base"

cd "$repo"
if "$here/checkout-base.sh" "$first_base" "$merge" > /dev/null 2>&1; then
  fail "a merge of another head was taken"
fi
ok "a commit that is neither the head nor a merge of it fails"

# The head merged into a commit of another branch, not working's.
git checkout -q -b elsewhere "$first_base"
commit elsewhere-1 > /dev/null
git merge -q --no-ff --no-edit "$head"
stray="$(git rev-parse HEAD)"
git checkout -q working
if "$here/checkout-base.sh" "$head" "$stray" working > /dev/null 2>&1; then
  fail "a merge into a commit not on working was taken"
fi
"$here/checkout-base.sh" "$head" "$stray" > /dev/null || fail "without the branch, the same merge's base is not read"
ok "a merge into a commit that is not on the base branch fails when the branch is given"
echo "test-checkout-base.sh: all passed"
