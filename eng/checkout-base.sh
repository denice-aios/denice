#!/usr/bin/env bash
# Copyright (c) Denice.ai. All rights reserved.
# Prints the base the CI checkout was built on, read from the checkout commit itself: for a pull request, GitHub's merge
# commit of the head into the base, whose parents are the base then the head; for a push, the commit itself.
# The pull request event's base.sha is not used: it is the base GitHub recorded for the pull request, and GitHub does not
# update it when the base branch moves, so it can differ from the base the merge commit was made on.
# Given the pull request's base branch, the base must also be one of that branch's commits, so the base the checkout
# records is tied to the branch and not only to the commit it came from (that needs the branch's history, as CI's version
# job has). Reading the parents themselves works in a shallow clone too, should a job that checks out at depth 1 use it.
#
# Usage: eng/checkout-base.sh <head sha> [commit, default HEAD] [base branch ref, such as origin/working]
set -euo pipefail

head="${1:?usage: eng/checkout-base.sh <head sha> [commit] [base branch ref]}"
commit="$(git rev-parse "${2:-HEAD}^{commit}")"
branch="${3:-}"
parents=()
while read -r parent; do
  parents+=("$parent")
done < <(git cat-file -p "$commit" | sed -n 's/^parent //p')

if [ "$commit" = "$head" ]; then
  base="$commit"
elif [ "${#parents[@]}" -eq 2 ] && [ "${parents[1]}" = "$head" ]; then
  base="${parents[0]}"
else
  echo "checkout-base.sh: $commit is neither $head nor a merge of it into a base (parents: ${parents[*]:-none})" >&2
  exit 2
fi

if [ -n "$branch" ] && ! git merge-base --is-ancestor "$base" "$branch"; then
  echo "checkout-base.sh: the base $base of $commit is not a commit of $branch" >&2
  exit 2
fi

echo "$base"
