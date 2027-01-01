#!/usr/bin/env bash
# The automatic back-merge (.github/workflows/backmerge.yml). Tim: "automatic merged is only to DOWN levels.  Humans have
# to determin if somethign goes up from fast -> main (or any inbetween)." After a push to main, dev or fast passes CI, the
# branch one level down (main -> dev -> fast -> working) gets what it is missing as a new merge commit with a later number
# (DECISIONS.md: "each as a new merge commit with a later number"; Tim: "Agreed..."), through a pull request opened by the
# denice-backmerge GitHub App, so its CI runs and it merges through that branch's merge queue.
#   - Nothing missing (merging the upper commit into the lower branch leaves the lower branch's tree as it is: the normal
#     case after a promotion up, whose merge commit the lower branch never gets): stop quietly.
#   - The merge is clean: the app's merge commit (lower branch tip + upper commit) goes on backmerge/<lower>-<short sha>,
#     and a pull request into the lower branch with auto-merge on (a merge commit, as the queue merges). Its head is a new
#     commit, so CI gives it a new, later number (.github/actions/ci-version-file: a commit's first run makes its number),
#     except a pure synchronization of an urgent fix, which carries the fix's number and delivers nothing
#     (eng/release-versions.sh carry).
#   - The merge conflicts: an issue naming the lower branch, the upper commit and the conflicting files.
#   An existing branch, pull request or open issue for the same commit is never duplicated.
#
# Usage:
#   eng/backmerge.sh lower <branch>                       the branch one level down (fails for working or any other)
#   eng/backmerge.sh merge <lower-commit> <upper-commit>  state=same | state=merged and commit=<merge commit> |
#                                                         state=conflict and conflict=<path> per conflicting file
#   eng/backmerge.sh run <upper-branch> <upper-commit>    the back-merge, as the app (CI only)
#   eng/backmerge.sh proof                                dry proof: a throwaway pull request into working, opened as
#                                                         the app, starts CI; then it is closed and its branch deleted
# run and proof (CI only) read GH_TOKEN (the app's token), REPOSITORY (owner/name) and APP_SLUG; run also reads RUN_URL
# (the upper commit's passing CI run) and proof RUN_ID. The checkout must hold every branch (fetch-depth 0).
set -euo pipefail

fail() { echo "backmerge.sh: $*" >&2; exit 1; }

# The chain, one level down each; never upward.
lower_of() {
  case "$1" in
    main) echo dev ;;
    dev) echo fast ;;
    fast) echo working ;;
    *) fail "'$1' has no branch below it to back-merge into (the chain is main -> dev -> fast -> working)" ;;
  esac
}

# merge_of <lower> <upper> <message>: what the lower commit is missing of the upper one, as key=value lines (see Usage).
# A clean merge that changes the lower tree becomes a merge commit object (lower first, upper second) with the message;
# nothing is checked out or pushed here.
merge_of() {
  local lower="$1" upper="$2" message="$3" out status=0 tree
  out="$(git merge-tree --write-tree --name-only --no-messages "$lower" "$upper")" || status=$?
  case "$status" in
    0)
      tree="$(head -n 1 <<< "$out")"
      if [ "$tree" = "$(git rev-parse "$lower^{tree}")" ]; then
        echo state=same
      else
        echo state=merged
        echo "commit=$(git commit-tree "$tree" -p "$lower" -p "$upper" -m "$message")"
      fi ;;
    1)
      echo state=conflict
      tail -n +2 <<< "$out" | sed '/^$/d' | sort -u | sed 's/^/conflict=/' ;;
    *) fail "git merge-tree $lower $upper failed ($status)" ;;
  esac
}

# value <key> <key=value lines>: every value of one key.
value() { sed -n "s/^$1=//p" <<< "$2"; }

summary() {
  echo "$*"
  if [ -n "${GITHUB_STEP_SUMMARY:-}" ]; then echo "$*" >> "$GITHUB_STEP_SUMMARY"; fi
}

# as_app: commits are the app's (<slug>[bot], with its GitHub user's noreply address).
as_app() {
  local login="$APP_SLUG[bot]" id
  id="$(gh api "users/$APP_SLUG%5Bbot%5D" --jq .id)"
  export GIT_AUTHOR_NAME="$login" GIT_COMMITTER_NAME="$login"
  export GIT_AUTHOR_EMAIL="$id+$login@users.noreply.github.com" GIT_COMMITTER_EMAIL="$id+$login@users.noreply.github.com"
}

# remote: this repository with the app's token (the app's pushes and pull requests start CI; GITHUB_TOKEN's do not).
remote() { echo "https://x-access-token:$GH_TOKEN@github.com/$REPOSITORY.git"; }

run() {
  local upper="$1" sha lower short branch tip result title existing body reviews approval pr
  lower="$(lower_of "$upper")"
  sha="$(git rev-parse --verify "$2^{commit}")"
  short="$(git rev-parse --short=7 "$sha")"
  tip="$(git rev-parse --verify "origin/$lower^{commit}")"
  branch="backmerge/$lower-$short"
  as_app
  result="$(merge_of "$tip" "$sha" "$(printf 'Back-merge %s %s into %s\n\nMerges %s at %s into %s at %s.' \
    "$upper" "$short" "$lower" "$upper" "$sha" "$lower" "$tip")")"

  case "$(value state "$result")" in
    same)
      summary "$lower is missing nothing of $upper $short: no back-merge." ;;

    conflict)
      title="Back-merge $upper $short into $lower conflicts"
      existing="$(gh issue list --repo "$REPOSITORY" --state open --limit 1000 --json number,title \
        | jq -r --arg t "$title" '.[] | select(.title == $t) | .number')"
      if [ -n "$existing" ]; then
        summary "$title: issue #$existing is already open."
        return 0
      fi
      body="$(printf '%s\n' \
        "Merging \`$upper\` at $sha into \`$lower\` at $tip conflicts, so no back-merge pull request was opened." \
        "" "Conflicting files:" "$(value conflict "$result" | sed 's/^/- `/; s/$/`/')" "" \
        "The upper commit passed CI: $RUN_URL" "" \
        "A person resolves it: merge \`$sha\` into \`$lower\` on \`$branch\` and open its pull request into \`$lower\`." \
        "" "Opened by .github/workflows/backmerge.yml (eng/backmerge.sh).")"
      summary "$title: opened $(gh issue create --repo "$REPOSITORY" --title "$title" --body "$body")" ;;

    merged)
      existing="$(gh pr list --repo "$REPOSITORY" --head "$branch" --state all --json number,state \
        --jq '.[] | "#\(.number) (\(.state))"')"
      if [ -n "$existing" ]; then
        summary "$branch already has pull request $existing: not opened again."
        return 0
      fi
      if [ -n "$(git ls-remote --heads "$(remote)" "refs/heads/$branch")" ]; then
        summary "$branch already exists: its pull request is opened from it as it is."
      else
        git push "$(remote)" "$(value commit "$result"):refs/heads/$branch"
      fi
      # The approvals the lower branch's rules require before its merge queue takes the pull request.
      reviews="$(gh api "repos/$REPOSITORY/rules/branches/$lower" \
        --jq '[.[] | select(.type == "pull_request") | .parameters.required_approving_review_count] | max // 0')"
      approval=""
      if [ "$reviews" -gt 0 ]; then
        approval="$(printf '\n%s' "\`$lower\` requires $reviews approving review(s): this pull request waits, open with auto-merge on, until a person approves it.")"
      fi
      body="$(printf '%s\n' \
        "Back-merges \`$upper\` at $sha into \`$lower\` at $tip, as a new merge commit on \`$branch\` (its own, later version number, unless it only synchronizes an urgent fix: then it carries the fix's number and is no new release)." \
        "" "The upper commit passed CI: $RUN_URL" "" \
        "Commits \`$lower\` is missing:" '```' "$(git log --no-merges --format='%h %s' "$tip..$sha" | head -n 50)" '```' "" \
        "Auto-merge is on: it merges through \`$lower\`'s merge queue, as a merge commit, once its checks pass.$approval" \
        "" "Tim: \"automatic merged is only to DOWN levels.  Humans have to determin if somethign goes up from fast -> main (or any inbetween).\"" \
        "" "Opened by .github/workflows/backmerge.yml (eng/backmerge.sh).")"
      pr="$(gh pr create --repo "$REPOSITORY" --base "$lower" --head "$branch" --title "Back-merge $upper $short into $lower" --body "$body")"
      gh pr merge "$pr" --repo "$REPOSITORY" --auto --merge
      summary "Opened $pr ($branch into $lower), auto-merge on." ;;

    *) fail "unexpected merge result: $result" ;;
  esac
}

# ci_run_of <commit>: the id of the first CI run of a pull request whose head is the commit, waiting up to 10 minutes.
ci_run_of() {
  local id waited=0
  while [ "$waited" -lt 600 ]; do
    sleep 10
    waited=$((waited + 10))
    id="$(gh api "repos/$REPOSITORY/actions/workflows/ci.yml/runs?head_sha=$1&event=pull_request" --jq '.workflow_runs[0].id // empty')" || return 1
    if [ -n "$id" ]; then
      echo "$id"
      return 0
    fi
  done
  return 1
}

# proof: a pull request the app opens starts CI, shown without touching fast, dev or main: working's head plus one empty
# commit, into working, closed (and its branch deleted) once a CI run exists for it, or when none starts in 10 minutes.
proof() {
  local tip commit branch pr ci status=0
  tip="$(git rev-parse --verify "origin/working^{commit}")"
  branch="backmerge-proof/$RUN_ID"
  as_app
  commit="$(git commit-tree "$(git rev-parse "$tip^{tree}")" -p "$tip" -m "Back-merge dry proof (run $RUN_ID): one empty commit on working")"
  git push "$(remote)" "$commit:refs/heads/$branch"
  if ! pr="$(gh pr create --repo "$REPOSITORY" --base working --head "$branch" --title "Back-merge dry proof (run $RUN_ID)" \
    --body "Throwaway: proves a pull request opened by the back-merge app starts CI. Closed by the same run.")"; then
    git push "$(remote)" --delete "$branch"
    fail "the app could not open the dry-proof pull request"
  fi
  summary "Opened $pr at $commit."
  ci="$(ci_run_of "$commit")" || status=$?
  gh pr close "$pr" --repo "$REPOSITORY" --delete-branch --comment "Dry proof done: closed by run $RUN_ID."
  [ "$status" -eq 0 ] || fail "no CI run started for $commit ($pr) within 10 minutes"
  summary "CI run $ci started for $pr: https://github.com/$REPOSITORY/actions/runs/$ci"
}

case "${1:-}" in
  lower) [ $# -eq 2 ] || fail "usage: lower <branch>"; lower_of "$2" ;;
  merge) [ $# -eq 3 ] || fail "usage: merge <lower-commit> <upper-commit>"; merge_of "$2" "$3" "Back-merge $3 into $2" ;;
  run) [ $# -eq 3 ] || fail "usage: run <upper-branch> <upper-commit>"; run "$2" "$3" ;;
  proof) [ $# -eq 1 ] || fail "usage: proof"; proof ;;
  *) fail "usage: eng/backmerge.sh lower|merge|run|proof ..." ;;
esac
