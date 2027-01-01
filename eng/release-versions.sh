#!/usr/bin/env bash
# The product's permanent release-number registry (#319): its own protected release-versions branch, never merged into
# a product branch: the registry commit records the integration, and merging it back would change the source tree.
# Each assignment is one permanent file,
# assignments/<series>/<patch>.json, recording the product, series, patch, integration commit, its exact tree, its
# predecessor on working, and the originating run and attempt. start.json records where numbering by this registry
# begins: the base commit on working (every later first-parent commit is assigned here) and, per series, the first patch
# it may assign (above every number issued before it). Neither start.json nor a record ever changes once written.
# start.json may also name, per series, the numbers imported from before the registry (imported): then no number below
# the series' first patch has a record unless it is imported, so a number never issued below it is never given later,
# and only an imported record may name carried, the full commit whose short hash its issued version carried (+<hash>).
#
# Usage, from the product checkout that holds the commits:
#   eng/release-versions.sh assign <registry> <product> <commit> <working> <run> <attempt>
#       On integration to working: the commit's assignment, made once in protected branch order. <working> is the
#       working branch's tip as this run sees it; the commit must be on its first-parent line, after the base. A retry
#       returns the original assignment, even after a lost response. Otherwise the commit's predecessor (its first
#       parent) must already hold its assignment (or be the base): until it does, this exits 75 and saves nothing, so a
#       later integration never takes a number ahead of an earlier one. The next patch of the commit's series
#       (eng/version.props at the commit) is appended with an ordinary, never forced, push, only if the registry still
#       points to the revision read; when another writer won, the registry is read again from the start.
#   eng/release-versions.sh import <registry> <product> <import file>
#       Once, before the first assignment: start.json and one record per number issued before the registry, from the
#       import file (JSON: product, base, series {<series>: <first patch>}, records [{patch, commit, carried, run,
#       attempt[, evidence]}]), in one registry commit by an ordinary push that creates the branch when it is missing.
#       Every imported commit is an integration on the base's first-parent line, at or before the base, in the series
#       its eng/version.props names, below that series' first patch, with carried in its history; one record per
#       number and per commit. Anything else stops the import before anything is pushed. Repeated on a registry that
#       holds exactly this import, it changes nothing; a registry holding anything else stops it.
#   eng/release-versions.sh lookup <registry> <product> <commit>
#       The commit's assignment, for a later build of the same commit: verified, never inferred. A commit with no
#       assignment yet exits 75, as assign does while it waits for a predecessor.
#   eng/release-versions.sh promote <registry> <product> <commit> <destination> <run> <attempt>
#       Record a verified branch merge separately from the assignment. The protected writer calls this after
#       checking the queue and branch history. This receipt only proves the merge, never publication.
#   eng/release-versions.sh source <registry> <product> <promoted commit> <destination> <source branch tip> [release tag]
#       For a promotion to <destination> (fast, dev or main), whose merge commits differ from working's: the one
#       assignment whose integration commit is the promoted commit or an ancestor of it, is in the history of the
#       promotion's source branch (working for fast, fast for dev, dev for main; its tip as given), and whose tree is
#       exactly the promoted commit's tree. A different merge commit carries the same source; another tree, another
#       branch, no such record, or more than one is refused. So is a downgrade: an assignment below the highest version,
#       in any series, already tagged on the destination. A release tag on the promoted commit must name exactly the
#       assignment; a commit at or before the registry's base keeps its historical release tag unchanged. An
#       emergency's record is never a promotion's source: a later tree that happens to match it is not that release.
#   eng/release-versions.sh emergency <registry> <product> <commit> <main tip> <run> <attempt>
#       For an urgent fix merged straight into main, once the trusted workflow has verified it as one
#       (.github/workflows/release-number.yml, eng/work/validate.py urgent-fix): the next patch of the commit's series
#       from the same counter as working's assignments, recorded with kind emergency and branch main, by the same
#       compare-and-push as assign; a retry returns the original. The commit must be main's tip, a pull request's merge
#       bringing a commit made on no protected branch (shape urgent-fix, below), carried by no assignment (so no
#       promotion), and leave eng/version.props as its first parent has it: only an integration into working starts a
#       new series.
#   eng/release-versions.sh lookup <registry> <product> <commit> [main]
#       The commit's assignment, for a later build of the same commit: verified, never inferred. A commit with no
#       assignment yet exits 75, as assign does while it waits for a predecessor. Without main: a working assignment, or
#       the record that a working synchronization carries an emergency's number (assign, below). With main: only an
#       emergency's record for exactly this commit.
#   eng/release-versions.sh carry <registry> <product> <commit> <branch> <previous tip | ->
#       For a pure synchronization of an emergency down the chain (eng/backmerge.sh: main -> dev -> fast -> working),
#       read only and stateless: the emergency's record, carried by a commit on dev, fast or working (<branch>) whose
#       first parent is the branch's previous tip (a push's before, a merge group's base; - for a pull request's head,
#       whose first parent must be on the branch's first-parent line). The commit is the back-merge itself, or the merge
#       of its pull request; the back-merge's second parent is on the upper branch's first-parent line and is the
#       emergency (from dev) or carries it the same way (from fast and working). Each merge holds exactly git's merge of
#       its parents, and the commit holds exactly git's merge of its first parent and the emergency: nothing but the
#       emergency's change. Its hash is the commit's own; nothing is written, so no second number and no release.
#       assign on such a working commit appends a synced/<commit>.json record instead of a number: the commit, its
#       own tree and first parent, the emergency's record and its tree. It is the predecessor the next integration
#       builds on.
#   eng/release-versions.sh verify <registry> <product> <commit> <destination> <previous tip | -> [release tag]
#       For a commit arriving on fast, dev or main, by its shape: an urgent fix's own emergency record (lookup main),
#       a synchronization's carried emergency (carry), anything else a promotion (source, from the branch below). A
#       promotion that fails source fails; it never falls back to an emergency. Prints kind=urgent-fix, sync or
#       promotion before the fields.
#   eng/release-versions.sh classify <commit> <branch> <previous tip | ->
#       The shape, from git alone (no registry): urgent-fix, sync or other (see shape below).
# Both read the registry afresh, verify every record they rely on (product, series, patch and file name agree, the
# commit is the only one with that record, and its tree is the commit's tree in this checkout), and print key=value
# lines: major_minor, height, hash (the version file's fields, eng/compute-build-id.sh), commit (the integration commit),
# and registry, the registry commit that added the record, kept as the build's evidence. With VERSION_FILE set: assign
# writes the fields there, replacing any number carried from a pull request; lookup and source write them when the file
# is missing (an expired artifact), and when it exists they refuse unless it holds exactly the registry's assignment, so
# a temporary copy is never trusted over the permanent record. Anything missing, inconsistent or unreachable fails, and
# nothing is ever renumbered.
# RELEASE_VERSIONS_WAIT=<reads>x<seconds>: a command that exits 75 (an earlier integration, or this commit's own
# assignment, still to come) reads the registry again from the start, up to <reads> times, <seconds> apart.
set -euo pipefail

if [ -n "${RELEASE_VERSIONS_WAIT:-}" ]; then
  [[ $RELEASE_VERSIONS_WAIT =~ ^([1-9][0-9]*)x([0-9]+(\.[0-9]+)?)$ ]] \
    || { echo "release-versions.sh: RELEASE_VERSIONS_WAIT '$RELEASE_VERSIONS_WAIT' is not <reads>x<seconds>" >&2; exit 1; }
  reads=${BASH_REMATCH[1]} pause=${BASH_REMATCH[2]}
  for ((read_number = 1; ; read_number++)); do
    status=0
    RELEASE_VERSIONS_WAIT='' "$0" "$@" || status=$?
    [ "$status" = 75 ] && [ "$read_number" -lt "$reads" ] || exit "$status"
    sleep "$pause"
  done
fi

BRANCH=release-versions
ATTEMPTS=${RELEASE_VERSIONS_ATTEMPTS:-20}
fail() { echo "release-versions.sh: $*" >&2; exit 1; }
wait_for() { echo "release-versions.sh: $*" >&2; exit 75; }

command=${1:-}
case $command in
  assign) [ $# -eq 7 ] || fail "usage: assign <registry> <product> <commit> <working> <run> <attempt>" ;;
  lookup) [ $# -eq 4 ] || [ $# -eq 5 ] || fail "usage: lookup <registry> <product> <commit> [main]" ;;
  source) [ $# -eq 6 ] || [ $# -eq 7 ] \
    || fail "usage: source <registry> <product> <promoted commit> <destination> <source branch tip> [release tag]" ;;
  import) [ $# -eq 4 ] || fail "usage: import <registry> <product> <import file>" ;;
  promote) [ $# -eq 7 ] || fail "usage: promote <registry> <product> <commit> <destination> <run> <attempt>" ;;
  emergency) [ $# -eq 7 ] || fail "usage: emergency <registry> <product> <commit> <main tip> <run> <attempt>" ;;
  carry) [ $# -eq 6 ] || fail "usage: carry <registry> <product> <commit> <branch> <previous tip | ->" ;;
  verify) [ $# -eq 6 ] || [ $# -eq 7 ] \
    || fail "usage: verify <registry> <product> <commit> <destination> <previous tip | -> [release tag]" ;;
  classify) [ $# -eq 4 ] || fail "usage: classify <commit> <branch> <previous tip | ->" ;;
  *) fail "usage: assign|lookup|source|import|promote|emergency|carry|verify|classify ..." ;;
esac
if [ "$command" = lookup ] && [ $# -eq 5 ] && [ "$5" != main ]; then fail "usage: lookup <registry> <product> <commit> [main]"; fi

# The chain, one level up each: the inverse of eng/backmerge.sh's lower_of (main -> dev -> fast -> working).
upper_of() { case $1 in dev) echo main ;; fast) echo dev ;; working) echo fast ;; *) return 1 ;; esac; }
# on_line <commit> <branch>: whether the commit was made on the protected branch: origin/<branch>'s first-parent line.
# grep reads the whole list: with pipefail, an early exit would make git's broken pipe look like an absence.
on_line() { git rev-list --first-parent "refs/remotes/origin/$2" 2> /dev/null | grep -x "$1" > /dev/null; }
parents() { git rev-list --parents -n 1 "$1" | cut -s -d' ' -f2-; }
# clean_merge <commit> <first> <second>: the commit's tree is exactly git's own merge of the two (no conflict, nothing
# changed inside the merge); eng/work/validate.py's clean_merge reads merges the same way.
clean_merge() {
  local merged
  merged=$(git merge-tree --write-tree --no-messages "$2" "$3" 2> /dev/null) || return 1
  [ "${merged%%$'\n'*}" = "$(git rev-parse "$1^{tree}")" ]
}
# shape <commit> <branch> <previous tip | ->: what a commit arriving on a protected branch is, from git alone. The
# commit is a push's or a merge group's (its first parent must be the previous tip, its second the change brought), or,
# with -, a pull request's head (the change brought itself).
#   urgent-fix  on main: the change brought was made on no protected branch, so it is no promotion (whose change was
#               made on dev) and no bare push.
#   sync        on dev, fast or working: a back-merge of a commit made on the branch above (eng/backmerge.sh: first
#               parent on this branch, second on the upper branch's first-parent line), brought directly or as the
#               head of its pull request.
#   other       anything else: a promotion, a bare push, a change of its own.
# Only the kind is read here; carry and emergency check the rest, and every check fails closed.
shape() {
  local commit=$1 branch=$2 previous=$3 first second extra brought upper line
  read -r first second extra <<< "$(parents "$commit")"
  if [ "$previous" = - ]; then
    brought=$commit
  elif [ "$first" = "$previous" ] && [ -n "$second" ] && [ -z "$extra" ]; then
    brought=$second
  else
    echo other; return
  fi
  if [ "$branch" = main ]; then
    for line in working fast dev main; do
      git rev-parse --verify --quiet "refs/remotes/origin/$line^{commit}" > /dev/null \
        || fail "the checkout has no origin/$line, so whether $commit brings a promotion cannot be told"
      if on_line "$brought" "$line"; then echo other; return; fi
    done
    echo urgent-fix; return
  fi
  upper=$(upper_of "$branch") || { echo other; return; }
  if [ "$previous" != - ] && on_line "$brought" "$upper"; then echo sync; return; fi
  read -r first second extra <<< "$(parents "$brought")"
  if [ -n "$second" ] && [ -z "$extra" ] && on_line "$first" "$branch" && on_line "$second" "$upper"; then echo sync; return; fi
  echo other
}
if [ "$command" = classify ]; then
  git rev-parse --verify --quiet "$2^{commit}" > /dev/null || fail "unknown commit $2"
  shape "$(git rev-parse "$2^{commit}")" "$3" "$4"
  exit 0
fi

registry=$2 product=$3
[[ $product =~ ^[a-z0-9][a-z0-9.-]*$ ]] || fail "invalid product '$product'"
if [ "$command" != import ]; then
  commit=$(git rev-parse --verify --quiet "$4^{commit}") || fail "unknown commit $4"
  tree=$(git rev-parse "$commit^{tree}")
fi

work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
# Scope authentication to this repository and process. The remote URL contains no credentials.
if [ -n "${GITHUB_SERVER_URL:-}" ] && [ -n "${GITHUB_REPOSITORY:-}" ] && [ "$registry" = "$GITHUB_SERVER_URL/$GITHUB_REPOSITORY.git" ]; then
  export GIT_CONFIG_COUNT=1 GIT_CONFIG_KEY_0="credential.$GITHUB_SERVER_URL.helper" GIT_CONFIG_VALUE_0="!gh auth git-credential"
fi
clone="$work/registry"
# Only an import may find the branch missing (ls-remote exit 2: no such branch); it then starts it with its own commit.
found_branch=0
git ls-remote --exit-code --heads "$registry" "$BRANCH" > /dev/null 2> "$work/err" || found_branch=$?
if [ "$command" = import ] && [ "$found_branch" = 2 ]; then
  git init -q -b "$BRANCH" "$clone" && git -C "$clone" remote add origin "$registry"
else
  git clone -q --single-branch --branch "$BRANCH" "$registry" "$clone" 2> "$work/err" || fail "cannot read the registry: $(cat "$work/err")"
fi
reg() { git -C "$clone" "$@"; }
reg config user.name "release-versions"
reg config user.email "release-versions@denice.invalid"
reg config commit.gpgsign false

# The series of a commit: <DeniceMajorMinor> in its own eng/version.props.
series_of() {
  git show "$1:eng/version.props" 2> /dev/null | sed -n 's|.*<DeniceMajorMinor>\([0-9][0-9]*\.[0-9][0-9]*\)</DeniceMajorMinor>.*|\1|p'
}

# start.json, checked: the base commit and the first patch per series.
read_start() {
  [ -f "$clone/start.json" ] || fail "the registry has no start.json"
  jq -e --arg p "$product" '
    .product == $p and (.base | type == "string" and test("^[0-9a-f]{40}$")) and
    (.series | type == "object" and all(to_entries[]; (.key | test("^[0-9]+\\.[0-9]+$")) and
      (.value | type == "number" and . >= 0 and . < 10000 and floor == .))) and
    (. as $start | (has("imported") | not) or (.imported | type == "object" and all(to_entries[]; .key as $s |
      ($start.series[$s] | type == "number") and (.value | type == "array" and length > 0 and . == unique and
      all(.[]; type == "number" and . >= 0 and floor == . and . < $start.series[$s])))))' "$clone/start.json" > /dev/null \
    || fail "start.json is not a valid start for $product"
  base=$(jq -r .base "$clone/start.json")
  git cat-file -e "$base^{commit}" 2> /dev/null || fail "the registry's base $base is not in this checkout"
}

# record <commit>: the path of the one valid record for the commit, or nothing. Every record is checked on the way,
# so one malformed or contradictory record stops the registry from being trusted at all.
record() {
  local found="" path
  while IFS= read -r path; do
    [[ $path =~ ^assignments/([0-9]+\.[0-9]+)/(0|[1-9][0-9]*)\.json$ ]] || fail "unexpected registry file $path"
    jq -e --arg p "$product" --arg s "${BASH_REMATCH[1]}" --argjson n "${BASH_REMATCH[2]}" '
      .product == $p and .series == $s and .patch == $n and
      (.commit | type == "string" and test("^[0-9a-f]{40}$")) and (.tree | type == "string" and test("^[0-9a-f]{40}$")) and
      (.predecessor | type == "string" and test("^[0-9a-f]{40}$")) and
      (.run | type == "string" and test("^[1-9][0-9]*$")) and (.attempt | type == "string" and test("^[1-9][0-9]*$")) and
      ((has("carried") | not) or (.carried | type == "string" and test("^[0-9a-f]{40}$"))) and
      (((has("kind") or has("branch")) | not) or (.kind == "emergency" and .branch == "main" and (has("carried") | not)))' \
      "$clone/$path" > /dev/null \
      || fail "invalid registry record $path"
    # Below a series' first patch only the imported numbers have records, and only they may name carried.
    jq -e --slurpfile start "$clone/start.json" --arg s "${BASH_REMATCH[1]}" --argjson n "${BASH_REMATCH[2]}" '
      $start[0] as $st | ((($st.imported // {})[$s] // []) | any(.[]; . == $n)) as $imported |
      (if ($st | has("imported")) and $n < ($st.series[$s] // 0) then $imported else true end) and
      (if has("carried") then $imported else true end)' "$clone/$path" > /dev/null \
      || fail "the registry record $path is not one start.json imports, below the first patch of ${BASH_REMATCH[1]} or naming carried"
    if [ "$(jq -r .commit "$clone/$path")" = "$1" ]; then
      [ -z "$found" ] || fail "two records name $1: $found and $path"
      found=$path
    fi
  done < <(reg ls-files assignments)
  if [ -n "$found" ]; then
    [ "$(jq -r .tree "$clone/$found")" = "$(git rev-parse "$1^{tree}")" ] \
      || fail "the record $found for $1 names another tree"
    [ "$(jq -r .series "$clone/$found")" = "$(series_of "$1")" ] \
      || fail "the record $found for $1 names another series than its eng/version.props"
    local carried
    carried=$(jq -r '.carried // empty' "$clone/$found")
    if [ -n "$carried" ]; then
      [ "$carried" != "$1" ] && git merge-base --is-ancestor "$carried" "$1" 2> /dev/null \
        || fail "the record $found for $1 names carried $carried, which is not in its history"
    fi
  fi
  # A number is permanent: no record, synced record or start.json may ever have been changed, removed or renamed in the
  # registry's history, so a record rewritten to name another commit (one number given twice), a start rewritten to
  # lower or reopen a number, or a rolled-back import is refused.
  local changed
  changed=$(reg log --format= --name-only --diff-filter=MDRTC -- assignments synced promotions start.json) || fail "cannot read the registry's history"
  [ -z "$changed" ] || fail "the registry's history changes or removes records: $(sort -u <<< "$changed" | tr '\n' ' ')"
  echo "$found"
}

answer() { # answer <record path> [<carrying commit> <evidence path>]: the record's fields, and the version file (above)
  local path=$1 carrier=${2:-} evidence_path=${3:-$1} series patch integration hash payload evidence
  series=$(jq -r .series "$clone/$path")
  patch=$(jq -r .patch "$clone/$path")
  integration=$(jq -r .commit "$clone/$path")
  # The version's hash: the integration commit's, or for an imported record the hash its issued version carried, or for
  # a synchronization its own commit's: its tree is not the emergency's.
  hash=$(jq -r '.carried // .commit' "$clone/$path")
  if [ -n "$carrier" ]; then hash=$carrier; fi
  hash=${hash:0:7}
  # The registry commit that added this record, not the registry's tip: the same receipt for every retry, lookup and
  # promotion, whatever assignments arrived later. Records are never changed (see record), so it was added once.
  evidence=$(reg log --format=%H --diff-filter=A -- "$evidence_path")
  [[ $evidence =~ ^[0-9a-f]{40}$ ]] || fail "no single registry commit added $evidence_path"
  payload=$(jq -cn --arg mm "$series" --argjson height "$patch" --arg hash "$hash" \
    '{major_minor: $mm, height: $height, hash: $hash}')
  if [ -n "${VERSION_FILE:-}" ]; then
    if [ "$command" != assign ] && [ -e "$VERSION_FILE" ]; then
      [ "$(jq -cs '.' "$VERSION_FILE" 2> /dev/null)" = "[$payload]" ] \
        || fail "the version file $VERSION_FILE does not hold the registry's assignment $payload for $integration"
    else
      echo "$payload" > "$VERSION_FILE"
    fi
  fi
  printf 'major_minor=%s\nheight=%s\nhash=%s\ncommit=%s\nregistry=%s\n' "$series" "$patch" "$hash" "$integration" "$evidence"
  if [ -n "$carrier" ]; then printf 'synced=%s\n' "$carrier"; fi
}

kind_of() { jq -r '.kind // ""' "$clone/$1"; }

# synced_fact <commit>: the path of the one valid synced record of a working commit, or nothing. Every synced record is
# checked on the way (as record checks assignments): it names this product, its own commit as its file name, that
# commit's tree and first parent, and an emergency's record holding the tree it names; and the commit is still a pure
# synchronization of that emergency (carried_record, from its first parent).
synced_fact() {
  local found="" path emergency
  while IFS= read -r path; do
    [[ $path =~ ^synced/([0-9a-f]{40})\.json$ ]] || fail "unexpected registry file $path"
    jq -e --arg p "$product" --arg c "${BASH_REMATCH[1]}" '
      def oid: type == "string" and test("^[0-9a-f]{40}$");
      .product == $p and .commit == $c and (.tree | oid) and (.predecessor | oid) and (.original_tree | oid) and
      (.record | type == "string" and test("^assignments/[0-9]+\\.[0-9]+/(0|[1-9][0-9]*)\\.json$")) and
      (.run | type == "string" and test("^[1-9][0-9]*$")) and (.attempt | type == "string" and test("^[1-9][0-9]*$"))' \
      "$clone/$path" > /dev/null || fail "invalid synced record $path"
    emergency=$(jq -r .record "$clone/$path")
    [ -f "$clone/$emergency" ] && [ "$(kind_of "$emergency")" = emergency ] \
      && [ "$(jq -r .tree "$clone/$emergency")" = "$(jq -r .original_tree "$clone/$path")" ] \
      || fail "the synced record $path names no emergency record with its original tree"
    if [ "${BASH_REMATCH[1]}" = "$1" ]; then found=$path; fi
  done < <(reg ls-files synced)
  if [ -n "$found" ]; then
    [ "$(jq -r .tree "$clone/$found")" = "$(git rev-parse "$1^{tree}")" ] \
      && [ "$(jq -r .predecessor "$clone/$found")" = "$(git rev-parse "$1^1")" ] \
      || fail "the synced record $found names another tree or first parent than $1 has"
    [ "$(carried_record "$1" working "$(git rev-parse "$1^1")")" = "$(jq -r .record "$clone/$found")" ] \
      || fail "the synced record $found names another emergency than $1 carries"
  fi
  echo "$found"
}

# carrier <commit>: the one ordinary assignment whose integration is the commit or in its history with exactly its
# tree (a promotion's source), or nothing. An emergency's record never is: its number was delivered on main itself.
carrier() {
  local found="" path integration tree
  tree=$(git rev-parse "$1^{tree}")
  while IFS= read -r path; do
    [ -z "$(kind_of "$path")" ] || continue
    integration=$(jq -r .commit "$clone/$path")
    git cat-file -e "$integration^{commit}" 2> /dev/null || continue
    git merge-base --is-ancestor "$integration" "$1" || continue
    [ "$(git rev-parse "$integration^{tree}")" = "$tree" ] || continue
    [ -z "$found" ] || fail "more than one assignment carries the source of $1: $found and $path"
    found=$path
  done < <(reg ls-files assignments)
  echo "$found"
}

# emergency_record <commit>: the emergency record naming exactly this commit; with none yet, exits 75 (it is written
# once the trusted workflow has verified the urgent fix). Any other record for it is refused.
emergency_record() {
  local found
  found=$(record "$1") || exit $?
  [ -n "$found" ] || wait_for "no emergency record for $1 yet"
  [ "$(kind_of "$found")" = emergency ] || fail "the record $found for $1 is not an emergency's"
  echo "$found"
}

# carried_record <commit> <branch> <previous tip | ->: the emergency's record a pure synchronization on dev, fast or
# working carries (carry, above), or a failure naming what does not hold. On main, the commit's own emergency record.
carried_record() {
  local commit=$1 branch=$2 previous=$3 upper first second extra merge base found emergency
  if [ "$branch" = main ]; then
    found=$(record "$commit") || exit $?
    [ -n "$found" ] && [ "$(kind_of "$found")" = emergency ] \
      || fail "$commit on main has no emergency record: only an emergency's number is carried down"
    echo "$found"; return
  fi
  upper=$(upper_of "$branch") || fail "the branch '$branch' is not dev, fast or working"
  read -r first second extra <<< "$(parents "$commit")"
  if [ "$previous" = - ]; then
    merge=$commit
  else
    [ -n "$second" ] && [ -z "$extra" ] && [ "$first" = "$previous" ] \
      || fail "$commit is not a merge onto $branch's previous tip $previous"
    if on_line "$second" "$upper"; then merge=$commit; else merge=$second; fi
  fi
  # The back-merge (eng/backmerge.sh merge_of: the lower branch's tip first, the upper commit second).
  read -r base second extra <<< "$(parents "$merge")"
  [ -n "$second" ] && [ -z "$extra" ] || fail "$merge is not a back-merge: it is not a merge of two commits"
  on_line "$base" "$branch" || fail "the back-merge $merge does not start from a commit made on $branch"
  on_line "$second" "$upper" || fail "the back-merge $merge does not bring a commit made on $upper"
  clean_merge "$merge" "$base" "$second" || fail "the back-merge $merge holds more than git's merge of its parents"
  if [ "$merge" != "$commit" ]; then
    clean_merge "$commit" "$first" "$merge" \
      || fail "$commit holds more than git's merge of $branch and its pull request's back-merge $merge"
  else
    first=$base
  fi
  found=$(carried_record "$second" "$upper" "$(git rev-parse "$second^1")") || exit $?
  # Nothing but the emergency's change: the commit is exactly git's merge of its first parent and the emergency.
  emergency=$(jq -r .commit "$clone/$found")
  clean_merge "$commit" "$first" "$emergency" \
    || fail "$commit brings more than the emergency $emergency: it is no pure synchronization"
  echo "$found"
}

# tagged_as <release tag> <record path>: a release tag must name exactly the record's number.
tagged_as() {
  [[ $1 =~ ^([0-9]+\.[0-9]+)\.([0-9]+)(-.+)?$ ]] || fail "the release tag '$1' is not MAJOR.MINOR.PATCH[-channel]"
  [ "${BASH_REMATCH[1]}.${BASH_REMATCH[2]}" = "$(jq -r '.series + "." + (.patch | tostring)' "$clone/$2")" ] \
    || fail "the release tag $1 contradicts the assignment $(jq -r '.series + "." + (.patch | tostring)' "$clone/$2")"
}

if [ "$command" = import ]; then
  file=$4
  [ -f "$file" ] || fail "no import file $file"
  jq -e --arg p "$product" '
    def oid: type == "string" and test("^[0-9a-f]{40}$");
    def count: type == "string" and test("^[1-9][0-9]*$");
    .product == $p and (.base | oid) and
    (.series | type == "object" and length > 0 and all(to_entries[]; (.key | test("^[0-9]+\\.[0-9]+$")) and
      (.value | type == "number" and . >= 0 and . < 10000 and floor == .))) and
    (.records | type == "array" and length > 0 and all(.[]; type == "object" and
      ((keys - ["evidence"]) == ["attempt", "carried", "commit", "patch", "run"]) and
      (.patch | type == "number" and . >= 0 and floor == .) and (.commit | oid) and (.carried | oid) and
      (.run | count) and (.attempt | count) and ((has("evidence") | not) or (.evidence | type == "string")))) and
    ([.records[].patch] | length == (unique | length)) and ([.records[].commit] | length == (unique | length))' \
    "$file" > /dev/null || fail "$file is not an import for $product with one record per number and per commit"
  base=$(jq -r .base "$file")
  git cat-file -e "$base^{commit}" 2> /dev/null || fail "the import's base $base is not in this checkout"
  staged="$work/import"
  mkdir -p "$staged/assignments"
  message="$work/message"
  echo "$product: import the numbers issued before the registry" > "$message"
  imported='{}'
  while IFS= read -r entry; do
    patch=$(jq -r .patch <<< "$entry") target=$(jq -r .commit <<< "$entry") carried=$(jq -r .carried <<< "$entry")
    git cat-file -e "$target^{commit}" 2> /dev/null || fail "the imported commit $target is not in this checkout"
    # grep reads the whole list: with pipefail, an early exit would make git's broken pipe look like a refusal.
    git rev-list --first-parent "$base" | grep -x "$target" > /dev/null \
      || fail "$target (number $patch) is not an integration on the first-parent line of the base $base"
    series=$(series_of "$target")
    [ -n "$series" ] || fail "no <DeniceMajorMinor> in eng/version.props at $target"
    first=$(jq -r --arg s "$series" '.series[$s] // empty' "$file")
    [ -n "$first" ] && [ "$patch" -lt "$first" ] || fail "number $patch of $target is not below the first patch of $series"
    [ "$carried" != "$target" ] && git merge-base --is-ancestor "$carried" "$target" 2> /dev/null \
      || fail "the carried $carried of $target is not in its history"
    mkdir -p "$staged/assignments/$series"
    jq -n --arg p "$product" --arg s "$series" --argjson n "$patch" --arg c "$target" \
      --arg t "$(git rev-parse "$target^{tree}")" --arg pre "$(git rev-parse "$target^1")" \
      --arg r "$(jq -r .run <<< "$entry")" --arg a "$(jq -r .attempt <<< "$entry")" --arg h "$carried" \
      '{product: $p, series: $s, patch: $n, commit: $c, tree: $t, predecessor: $pre, run: $r, attempt: $a, carried: $h}' \
      > "$staged/assignments/$series/$patch.json"
    imported=$(jq -c --arg s "$series" --argjson n "$patch" '.[$s] = ((.[$s] // []) + [$n] | sort)' <<< "$imported")
    echo "$series.$patch: $target, run $(jq -r .run <<< "$entry") attempt $(jq -r .attempt <<< "$entry")$(jq -r '.evidence // "" | if . == "" then "" else " (" + . + ")" end' <<< "$entry")" >> "$message"
  done < <(jq -c '.records | sort_by(.patch) | .[]' "$file")
  jq -n --arg p "$product" --arg b "$base" --argjson s "$(jq -c .series "$file")" --argjson i "$imported" \
    '{product: $p, base: $b, series: $s, imported: $i}' > "$staged/start.json"
  # A registry that already holds a start: the import is repeated only exactly as it was.
  if [ -e "$clone/start.json" ] || [ -n "$(reg ls-files 2> /dev/null)" ]; then
    while IFS= read -r path; do
      cmp -s "$staged/$path" "$clone/$path" || fail "the registry already holds another $path: the import stops"
    done < <(cd "$staged" && find start.json assignments -type f | sort)
    read_start
    while IFS= read -r path; do
      [ "$(record "$(jq -r .commit "$staged/$path")")" = "$path" ] || fail "the registry does not hold up $path"
    done < <(cd "$staged" && find assignments -type f | sort)
    echo "imported=unchanged"
    exit 0
  fi
  cp -R "$staged/." "$clone/"
  reg add start.json assignments
  reg commit -q -F "$message"
  # Checked through the reader on the import's own commit before anything is pushed.
  read_start
  while IFS= read -r path; do
    [ "$(record "$(jq -r .commit "$clone/$path")")" = "$path" ] || fail "the import does not hold up for $path"
  done < <(cd "$staged" && find assignments -type f | sort)
  imported_revision=$(reg rev-parse HEAD)
  reg push -q origin "HEAD:refs/heads/$BRANCH" 2> "$work/err" || fail "the import was refused: $(cat "$work/err")"
  reg fetch -q origin "$BRANCH"
  [ "$(reg rev-parse FETCH_HEAD)" = "$imported_revision" ] || fail "the registry does not hold the import $imported_revision"
  echo "imported=$imported"
  echo "registry=$imported_revision"
  exit 0
fi

# The originating run and attempt of a write.
written_by() {
  run=$1 attempt=$2
  [[ $run =~ ^[1-9][0-9]*$ && $attempt =~ ^[1-9][0-9]*$ ]] || fail "the originating run and attempt must be positive numbers"
}

# append: the one compare-and-push every write shares (assign, emergency, and a working synchronization's record). Each
# try reads the registry afresh: saved prints the path of this commit's file if the registry already holds it (a retry,
# or another writer of the same commit: it is answered), else prepare writes the next file into the clone and prints its
# path. It is pushed as an ordinary commit only if the registry still points to the revision read; when another writer
# won, the registry is read again from the start. A saved file is read back from the registry before it is answered.
append() {
  local try path read_revision
  for ((try = 1; try <= ATTEMPTS; try++)); do
    path=$(saved)
    if [ -n "$path" ]; then answered "$path"; exit 0; fi
    path=$(prepare) || exit $?
    reg add "$path"
    reg commit -q -m "$product $(described "$path"): $commit"
    read_revision=$(reg rev-parse HEAD^)
    if reg push -q origin "HEAD:refs/heads/$BRANCH" 2> "$work/err"; then
      # The saved file, read back from the registry itself.
      reg fetch -q origin "$BRANCH"
      reg merge-base --is-ancestor HEAD FETCH_HEAD || fail "the registry no longer holds the saved assignment"
      reg reset -q --hard FETCH_HEAD
      [ "$(saved)" = "$path" ] || fail "the registry holds $(saved), not $path, for $commit"
      [ "$(jq -r '[.run, .attempt] | join(" ")' "$clone/$path")" = "$run $attempt" ] \
        || fail "the saved record names another run or attempt than $run $attempt"
      answered "$path"
      exit 0
    fi
    # Another writer won: read the registry again from the revision it now holds.
    reg fetch -q origin "$BRANCH" || fail "cannot read the registry again: $(cat "$work/err")"
    [ "$(reg rev-parse FETCH_HEAD)" != "$read_revision" ] || fail "the push was refused: $(cat "$work/err")"
    reg reset -q --hard FETCH_HEAD
  done
  fail "no assignment after $ATTEMPTS attempts"
}
described() { # the registry commit's subject: the number, or what a synced record carries
  case $1 in
    promotions/*) echo "promotion to $destination" ;;
    assignments/*) jq -r '.series + "." + (.patch | tostring)' "$clone/$1" ;;
    *) echo "synchronization carrying $(jq -r '.record' "$clone/$1")" ;;
  esac
}

# next_number <series> [kind]: the next file of the series' one counter, written into the clone, its path printed:
# working's assignments and main's emergencies take their numbers from the same count.
next_number() {
  local series=$1 kind=${2:-} first highest patch path
  read_start
  first=$(jq -r --arg s "$series" '.series[$s] // 0' "$clone/start.json") || fail "cannot read start.json"
  highest=$(reg ls-files "assignments/$series" | sed -n 's|.*/\([0-9][0-9]*\)\.json$|\1|p' | sort -n | tail -1) \
    || fail "cannot list the series $series"
  patch=$(( ${highest:-$((first - 1))} + 1 ))
  [ "$patch" -ge "$first" ] || patch=$first
  [ "$patch" -lt 10000 ] || fail "series $series has reached 10000: bump the minor version"
  path="assignments/$series/$patch.json"
  [ ! -e "$clone/$path" ] || fail "$path exists although no record had that number"
  mkdir -p "$clone/assignments/$series" || fail "cannot write $path"
  jq -n --arg p "$product" --arg s "$series" --argjson n "$patch" --arg c "$commit" --arg t "$tree" \
    --arg pre "$predecessor" --arg r "$run" --arg a "$attempt" --arg k "$kind" \
    '{product: $p, series: $s, patch: $n, commit: $c, tree: $t, predecessor: $pre, run: $r, attempt: $a}
     + (if $k == "" then {} else {kind: $k, branch: "main"} end)' > "$clone/$path" || fail "cannot write $path"
  echo "$path"
}

read_start
if [ "$command" = lookup ]; then
  if [ "${5:-}" = main ]; then
    # Only a commit that is an urgent fix on main may wait for its record: one on main's first-parent line, shaped as an
    # urgent fix there. Anything else (a synchronization, a promotion, a commit of another branch) is refused at once, so
    # "no record yet" (75) is never the answer for a commit that can never have one.
    on_line "$commit" main && [ "$(shape "$commit" main "$(git rev-parse "$commit^1" 2> /dev/null || echo -)")" = urgent-fix ]       || fail "$commit is not an urgent fix on main, so it has no emergency record"
    found=$(emergency_record "$commit")
    answer "$found"
    exit 0
  fi
  path=$(record "$commit")
  if [ -n "$path" ]; then
    [ -z "$(kind_of "$path")" ] || fail "the record $path for $commit is an emergency's, not a working assignment"
    answer "$path"
    exit 0
  fi
  path=$(synced_fact "$commit")
  [ -n "$path" ] || wait_for "no assignment for $commit yet"
  answer "$(jq -r .record "$clone/$path")" "$commit" "$path"
  exit 0
fi
promoted() { # promoted <destination> <source branch tip> [release tag]: the source command, for $commit
  local destination=$1 release=${3:-} source_tip tagged found integration
  case $destination in fast | dev | main) ;; *) fail "the destination '$destination' is not fast, dev or main" ;; esac
  source_tip=$(git rev-parse --verify --quiet "$2^{commit}") || fail "unknown source branch tip $2"
  if [ -n "$release" ]; then
    [[ $release =~ ^([0-9]+\.[0-9]+)\.([0-9]+)(-.+)?$ ]] || fail "the release tag '$release' is not MAJOR.MINOR.PATCH[-channel]"
    tagged="${BASH_REMATCH[1]}.${BASH_REMATCH[2]}"
    if git merge-base --is-ancestor "$commit" "$base"; then
      # Released before the registry began: the historical number stands, outside the registry.
      printf 'historical=%s\ncommit=%s\n' "$tagged" "$commit"
      return 0
    fi
  fi
  # Every record is checked by record(); then the one integration this promotion carries.
  record "$commit" > /dev/null
  found=$(carrier "$commit")
  [ -n "$found" ] || fail "no assignment carries the source tree of $commit from an earlier integration"
  integration=$(jq -r .commit "$clone/$found")
  [ "$(record "$integration")" = "$found" ] || fail "the record $found does not hold up for $integration"
  git merge-base --is-ancestor "$integration" "$source_tip" \
    || fail "the integration $integration is not in the history of the promotion's source branch ($source_tip)"
  [ -z "$release" ] || tagged_as "$release" "$found"
  # No downgrade (not_below). A release from before the registry returned above.
  not_below "$found" "$destination" "$release"
  answer "$found"
}

# not_below <record path> <destination> [release tag]: no version already tagged on the destination, in any series, is
# above the record's (0.2.42 never follows 0.3.0), compared as numbers, never as text (0.2.9 is below 0.2.10, 0.9.50
# below 0.10.0). Only a new delivery is checked. A redeploy is a release of this destination on this very commit: its
# tag has the destination's suffix and points at the commit. An earlier channel's tag (a fast tag carried to dev) still
# fixes the number above, but it is no publication here, so the check runs.
not_below() {
  local series patch suffix highest top_major top_minor top_patch major minor
  series=$(jq -r .series "$clone/$1") patch=$(jq -r .patch "$clone/$1")
  case $2 in fast) suffix=-internal ;; dev) suffix=-pre-release ;; main) suffix="" ;;
    *) fail "the destination '$2' is not fast, dev or main" ;; esac
  if [ -n "${3:-}" ] && [ "$3" = "$series.$patch$suffix" ] \
     && [ "$(git rev-parse --verify --quiet "refs/tags/$3^{commit}")" = "$commit" ]; then
    return 0
  fi
  highest=$(git tag --list | sed -n "s/^\\([0-9][0-9]*\\)\\.\\([0-9][0-9]*\\)\\.\\([0-9][0-9]*\\)${suffix}\$/\\1 \\2 \\3/p" \
    | sort -n -k1,1 -k2,2 -k3,3 | tail -1)
  [ -n "$highest" ] || return 0
  read -r top_major top_minor top_patch <<< "$highest"
  major=${series%%.*} minor=${series#*.}
  if (( major < top_major || (major == top_major && (minor < top_minor || (minor == top_minor && patch < top_patch))) )); then
    fail "delivering $series.$patch to $2 would go below $top_major.$top_minor.$top_patch, already released there"
  fi
}

if [ "$command" = promote ] || [ "$command" = verify ]; then
  destination=$5
  case $destination in fast) from=working ;; dev) from=fast ;; main) from=dev ;;
    *) fail "the destination '$destination' is not fast, dev or main" ;; esac
fi

# A promotion records the destination merge and the immutable working assignment that it carries.
# Writer and readers both verify the same source. The receipt can never allocate another patch.
if [ "$command" = promote ]; then
  destination=$5
  written_by "$6" "$7"
  on_line "$commit" "$destination" || fail "no such merge on $destination"
  previous=$(git rev-parse "$commit^1")
  [ "$(shape "$commit" "$destination" "$previous")" = other ] || fail "not a promotion"
  path_to_receipt="promotions/$destination/$commit.json"
  saved() {
    local integration receipt
    set -e
    promoted "$destination" "refs/remotes/origin/$from" > "$work/promoted"
    integration=$(sed -n 's/^commit=//p' "$work/promoted")
    receipt=$(sed -n 's/^registry=//p' "$work/promoted")
    [[ $integration =~ ^[0-9a-f]{40}$ && $receipt =~ ^[0-9a-f]{40}$ ]] || fail "incomplete assignment"
    jq -n --arg product "$product" --arg branch "$destination" --arg commit "$commit" --arg tree "$tree" \
      --arg integration "$integration" --arg assignment "$receipt" --arg run "$run" --arg attempt "$attempt" \
      '{product:$product,branch:$branch,commit:$commit,tree:$tree,integration:$integration,assignment:$assignment,run:$run,attempt:$attempt}' > "$work/receipt"
    if [ -e "$clone/$path_to_receipt" ]; then
      jq -e --slurpfile expected "$work/receipt" '
        def count: type == "string" and test("^[1-9][0-9]*$");
        (.run|count) and (.attempt|count) and (del(.run,.attempt) == ($expected[0]|del(.run,.attempt)))' \
        "$clone/$path_to_receipt" > /dev/null || fail "conflicting promotion receipt for $commit"
      echo "$path_to_receipt"
    fi
  }
  prepare() {
    mkdir -p "$clone/promotions/$destination"
    cp "$work/receipt" "$clone/$path_to_receipt" || fail "cannot save the promotion receipt"
    echo "$path_to_receipt"
  }
  answered() {
    cat "$work/promoted"
    echo "promotion=$1"
  }
  append
fi

if [ "$command" = source ]; then
  promoted "$5" "$6" "${7:-}"
  exit 0
fi
if [ "$command" = carry ] || [ "$command" = verify ]; then
  destination=$5 previous=$6
  # A previous tip that is no commit here (none, or a new branch's zeros) matches no first parent: no synchronization.
  if [ "$previous" != - ]; then previous=$(git rev-parse --verify --quiet "$6^{commit}" || echo "$6"); fi
fi
if [ "$command" = carry ]; then
  found=$(carried_record "$commit" "$destination" "$previous")
  answer "$found" "$commit" "$found"
  exit 0
fi
if [ "$command" = verify ]; then
  release=${7:-}
  # The shape decides, before anything is read: a promotion is only ever verified as a promotion, so none of its
  # failures (another source, a downgrade, a contradicting tag, an unreadable registry) can end in another kind's number.
  kind=$(shape "$commit" "$destination" "$previous")
  case $kind in
    urgent-fix)
      found=$(emergency_record "$commit")
      [ -z "$release" ] || tagged_as "$release" "$found"
      not_below "$found" main "$release"
      echo kind=urgent-fix
      answer "$found" ;;
    sync)
      found=$(carried_record "$commit" "$destination" "$previous")
      [ -z "$release" ] || fail "the release tag $release names a synchronization, which delivers nothing"
      echo kind=sync
      answer "$found" "$commit" "$found" ;;
    *)
      promoted "$destination" "refs/remotes/origin/$from" "$release" > "$work/promoted"
      grep -q '^historical=' "$work/promoted" || echo kind=promotion
      cat "$work/promoted" ;;
  esac
  exit 0
fi

if [ "$command" = emergency ]; then
  written_by "$6" "$7"
  predecessor=$(git rev-parse --verify --quiet "$commit^1") || fail "$commit has no first parent"
  series=$(series_of "$commit")
  [ -n "$series" ] || fail "no <DeniceMajorMinor> in eng/version.props at $commit"
  saved() {
    local found
    found=$(record "$commit")
    [ -z "$found" ] || [ "$(kind_of "$found")" = emergency ] || fail "the record $found for $commit is not an emergency's"
    echo "$found"
  }
  answered() { answer "$1"; }
  prepare() { next_number "$series" emergency; }
  # A retry returns the original; only a commit with no record yet is checked as a new emergency.
  existing=$(saved)
  if [ -z "$existing" ]; then
    [ "$(git rev-parse --verify --quiet "$5^{commit}")" = "$commit" ] || fail "$commit is not main's tip ($5)"
    [ "$(shape "$commit" main "$predecessor")" = urgent-fix ] \
      || fail "$commit is not an urgent fix: no pull request's merge bringing a commit made on no protected branch"
    git diff --quiet "$predecessor" "$commit" -- eng/version.props \
      || fail "$commit changes eng/version.props: only an integration into working starts a new series"
    promotion=$(carrier "$commit")
    [ -z "$promotion" ] || fail "$commit carries $promotion: it is a promotion, not an emergency"
  fi
  append
fi

working=$(git rev-parse --verify --quiet "$5^{commit}") || fail "unknown working tip $5"
written_by "$6" "$7"
# The commit must be an integration on working's protected first-parent line, after the base.
# grep reads the whole list: with pipefail, an early exit would make git's broken pipe look like a refusal.
git rev-list --first-parent "$base..$working" | grep -x "$commit" > /dev/null \
  || fail "$commit is not an integration on working's first-parent line after the registry's base"
predecessor=$(git rev-parse "$commit^1")
series=$(series_of "$commit")
[ -n "$series" ] || fail "no <DeniceMajorMinor> in eng/version.props at $commit"

# A pure synchronization of an emergency (carry) takes no number: its synced record carries the emergency's. Any other
# commit, a back-merge bringing anything more included, is an ordinary integration with the next number.
if [ "$(shape "$commit" working "$predecessor")" = sync ] \
   && emergency=$(carried_record "$commit" working "$predecessor" 2> "$work/not-synced"); then
  saved() { synced_fact "$commit"; }
  answered() { answer "$emergency" "$commit" "$1"; }
  prepare() {
    mkdir -p "$clone/synced" || fail "cannot write synced/$commit.json"
    jq -n --arg p "$product" --arg c "$commit" --arg t "$tree" --arg pre "$predecessor" --arg e "$emergency" \
      --arg o "$(jq -r .tree "$clone/$emergency")" --arg r "$run" --arg a "$attempt" \
      '{product: $p, commit: $c, tree: $t, predecessor: $pre, record: $e, original_tree: $o, run: $r, attempt: $a}' \
      > "$clone/synced/$commit.json" || fail "cannot write synced/$commit.json"
    echo "synced/$commit.json"
  }
  append
fi
saved() { record "$commit"; }
answered() { answer "$1"; }
prepare() {
  # The predecessor holds its number, or the synced record that carries one, before this integration takes the next.
  local before=""
  if [ "$predecessor" != "$base" ]; then
    before=$(record "$predecessor") || exit $?
    if [ -z "$before" ]; then before=$(synced_fact "$predecessor") || exit $?; fi
    [ -n "$before" ] || wait_for "waiting for $predecessor, the integration before $commit, to be assigned first"
  fi
  next_number "$series"
}
append
