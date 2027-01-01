#!/usr/bin/env bash
# Tests eng/compute-build-id.sh, the one owner of the Denice version, in a scratch git repository:
#   1. The height is the number of first-parent commits since the commit that set <DeniceMajorMinor> in
#      eng/version.props; a merge counts once; another change to eng/version.props does not reset it.
#   2. A new minor starts the height again at 0, also when it is not committed yet.
#   3. The same commit gives the same number on every run (in a CI pull request run, only the run and attempt differ).
#   4. A local build is MAJOR.MINOR.(HEIGHT+10000)-local+hash, with `.dirty` added to the hash (never to the pre-release)
#      when a tracked file has uncommitted changes; other channels never carry `.dirty`.
#   5. A height of 10000 fails and asks for the minor to be bumped.
#   6. The commit's version file (Tim: "WE MAKE THE VErsion FILE ONCE!  ITS LIVES THE LIFE OF THE COMMIT -> TROUGH JOINS UP
#      TO FINAL BRANCH -> THAT file is used to compute any BUILDS... BUT THE channel indicator CAN GET CHANGED on later
#      builds."): a first run writes the number only, a second run on another channel reads it and changes only the
#      channel; a file of the earlier clock scheme (no height) counts as missing, so the commit's height is computed and
#      written.
#   7. The hash and height are the given commit's own.
#   8. Release first: a release tag gives the number without its channel indicator and rewrites the file, a release of
#      the earlier clock scheme keeping its number; a tag that is not MAJOR.MINOR.<number>[-channel] fails.
#   9. A shallow clone fails instead of counting a wrong height.
#  10. A supplied DENICE_HEIGHT and DENICE_HASH (a CI job's number) give the same number on another channel, also in a
#      shallow clone.
#  11. Without git, a local build is stamped +local, and in CI both the script and the MSBuild mirror
#      (eng/version.compute.targets) refuse to; the MSBuild check runs where the .NET SDK is installed.
#  12. A promotion to fast, dev or main (DENICE_RELEASE_BRANCH) never computes a new number: it needs a valid version
#      file or release, and the destination's release tag on another commit refuses it; on the commit itself it is the
#      retry of its own publication.
#  13. A pull request build in CI names its pull request, run, attempt and tested merge and takes no release number;
#      pr-0, the probe channel, keeps one version across launches.
# Runs in the CI version job before the run's own number is made.
set -euo pipefail

here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
fail() { echo "test-compute-build-id.sh: FAIL $*" >&2; exit 1; }
ok() { echo "test-compute-build-id.sh: ok  $*"; }

# A scratch repository holding the script and a version.props, so commits and minors can be made freely.
repo="$work/repo"
mkdir -p "$repo/eng"
cp "$here/compute-build-id.sh" "$repo/eng/"
git -C "$repo" init -q -b main
git -C "$repo" config user.email test@example.invalid
git -C "$repo" config user.name test
git -C "$repo" config commit.gpgsign false
props() { printf '<Project>\n  <!-- %s -->\n  <PropertyGroup>\n    <DeniceMajorMinor>%s</DeniceMajorMinor>\n  </PropertyGroup>\n</Project>\n' "$2" "$1" \
  > "$repo/eng/version.props"; }
commit() { echo "$1" > "$repo/file.txt"; git -C "$repo" add -A; git -C "$repo" commit -q -m "$1"; }
# Outside a CI run unless a case says otherwise: a pull request build in CI also names its run and attempt.
compute() { env -u CI -u GITHUB_RUN_ID -u GITHUB_RUN_ATTEMPT -u TESTED_COMMIT GITHUB_OUTPUT='' "$repo/eng/compute-build-id.sh" "$@"; }
# in_run <run> <attempt> <tested commit> <arguments...>: the script as a CI run of a pull request calls it.
in_run() { env -u CI GITHUB_OUTPUT='' GITHUB_RUN_ID="$1" GITHUB_RUN_ATTEMPT="$2" TESTED_COMMIT="$3" "$repo/eng/compute-build-id.sh" "${@:4}"; }
# value <key> <key=value output>: one field of compute-build-id.sh's output.
value() { sed -n "s/^$1=//p" <<< "$2"; }
expect() { # expect <key> <expected> <output> <what>
  [ "$(value "$1" "$3")" = "$2" ] || fail "$4: $1 is '$(value "$1" "$3")', expected '$2'"
}

# 1. Height.
props 0.2 first; commit "set 0.2"
expect height 0 "$(compute '')" "the commit that set 0.2"
commit a; commit b; commit c
expect height 3 "$(compute '')" "three commits after it"
# Two different lines of history can reach the same height. A promotion must check the
# destination tag even while its own build is labelled as a PR or merge group.
published="$work/prior.json"
compute working "$published" > /dev/null
for branch in fast dev main; do
  tag="$(value tag "$(compute "$branch" "$published")")"
  git -C "$repo" tag "$tag" HEAD~1
  for channel in pr-12 merge-queue "$branch"; do
    if message="$(DENICE_RELEASE_BRANCH="refs/heads/$branch" compute "$channel" "$published" 2>&1)"; then
      fail "$channel accepted the existing tag $tag"
    fi
    [[ "$message" == *"$tag"* ]] || fail "collision did not name $tag"
  done
  git -C "$repo" tag -d "$tag" >/dev/null
  expect tag "$tag" "$(DENICE_RELEASE_BRANCH="$branch" compute "$branch" "$published")" "free tag"
  # A retry of this commit's own publication: the tag already on this very commit names the same number again.
  git -C "$repo" tag "$tag" HEAD
  expect tag "$tag" "$(DENICE_RELEASE_BRANCH="$branch" compute "$branch" "$published" 2> /dev/null)" "a retry on the tagged commit"
  git -C "$repo" tag -d "$tag" >/dev/null
done
git -C "$repo" tag 0.2.3-internal HEAD~1
expect tag 0.2.3-pr-12 "$(DENICE_RELEASE_BRANCH=dev compute pr-12 "$published")" "an earlier channel may already have shipped"
expect tag 0.2.3-working "$(DENICE_RELEASE_BRANCH=working compute working)" "working publishes no release"
git -C "$repo" tag -d 0.2.3-internal >/dev/null
ok "only a tag already taken in the destination channel by another commit blocks publication; the tagged commit's own retry passes"

# Two feature branches both reached height 3. Replay the version payloads the
# allocator supplies after their successive integrations into working.
first_source="$(git -C "$repo" rev-parse HEAD)"
git -C "$repo" switch -q -c repair HEAD~1
commit repair
second_source="$(git -C "$repo" rev-parse HEAD)"
for source in "$first_source" "$second_source"; do
  expect height 3 "$(compute local '' "$source")" "the two branches have equal height"
done
assignment="$work/assignment.json"
assign() {
  jq -n --argjson height "$1" --arg hash "${2:0:7}" \
    '{major_minor: "0.2", height: $height, hash: $hash}' > "$assignment"
}
assign 3 "$first_source"
expect tag 0.2.3-internal "$(DENICE_RELEASE_BRANCH=fast compute fast "$assignment" "$first_source")" "first assignment"
git -C "$repo" tag 0.2.3-internal "$first_source"
assign 4 "$second_source"
expect version "0.2.4-internal+${second_source:0:7}" "$(DENICE_RELEASE_BRANCH=fast compute fast "$assignment" "$second_source")" "next assignment"

# A Beta promotion may start before Alpha's number is available. With the
# destination tag still free, the tag guard alone cannot stop a fallback to 3.
pending="$work/pending.json"
refuse_assignment() {
  if message="$(DENICE_RELEASE_BRANCH="$1" compute "$2" "$pending" "$second_source" 2>&1)"; then
    fail "the promotion accepted $3"
  fi
  [[ "$message" == *"version assignment"* ]] || fail "$3 failed for another reason: $message"
}
refuse_assignment dev pr-12 "a missing assignment"
[ ! -e "$pending" ] || fail "the promotion saved an unassigned number"
for invalid in '' '{' '{"combined":123}' '{"major_minor":"0.2","height":3}' \
  '{"major_minor":"0.2","height":-1,"hash":"abcdef0"}' '{"major_minor":"0.2","height":10000,"hash":"abcdef0"}' \
  '{"major_minor":"0.2","height":4,"hash":"bad"}' "$(cat "$assignment" "$assignment")"; do
  printf '%s' "$invalid" > "$pending"
  cp "$pending" "$work/before"
  refuse_assignment refs/heads/fast merge-queue "an invalid assignment in the queue"
  refuse_assignment main main "an invalid assignment on push"
  cmp -s "$pending" "$work/before" || fail "a refused assignment was overwritten"
done
cp "$assignment" "$pending"
expect version "0.2.4-pr-12+${second_source:0:7}" \
  "$(DENICE_RELEASE_BRANCH=dev compute pr-12 "$pending" "$second_source")" "Beta retry after assignment"
cmp -s "$pending" "$assignment" || fail "a retry changed the assignment"
for branch in dev main; do
  suffix=""
  if [ "$branch" = dev ]; then suffix="-pre-release"; fi
  expect version "0.2.4$suffix+${second_source:0:7}" \
    "$(DENICE_RELEASE_BRANCH="$branch" compute "$branch" "$assignment" "$second_source")" "same assignment on $branch"
done
git -C "$repo" tag -d 0.2.3-internal >/dev/null
git -C "$repo" switch -q main
ok "equal-height branches keep distinct assignments across promotions"
git -C "$repo" switch -q -c side
commit side-1; commit side-2
git -C "$repo" switch -q main
git -C "$repo" merge -q --no-ff -m "merge side" side
expect height 4 "$(compute '')" "a merge of two commits"
props 0.2 "a comment changed"; commit "touch version.props"
out="$(compute '')"
expect height 5 "$out" "a change to version.props that keeps the minor"
expect tag 0.2.5 "$out" "a main build"
ok "height counts first-parent commits since the minor was set: $(value version "$out")"

# 2. A new minor starts again at 0.
props 0.3 bumped
expect height 0 "$(compute '')" "an uncommitted bump to 0.3"
commit "set 0.3"
expect tag 0.3.0 "$(compute '')" "the commit that set 0.3"
commit d
expect tag 0.3.1-pre-release "$(compute dev)" "a commit after 0.3"
ok "a new minor starts at 0 (uncommitted and committed)"

# 3. The same commit gives the same number on every run. Outside a CI run that is the whole version; a pull request
#    build in CI also names its run and attempt (section 13), so two attempts share the number and hash and differ only
#    there.
[ "$(compute pr-7)" = "$(compute pr-7)" ] || fail "two runs of the same commit differ"
head_now="$(git -C "$repo" rev-parse HEAD)"
attempt_one="$(in_run 1001 1 "$head_now" pr-7)"
attempt_two="$(in_run 1001 2 "$head_now" pr-7)"
for key in height patch hash; do
  [ "$(value "$key" "$attempt_one")" = "$(value "$key" "$attempt_two")" ] || fail "two attempts of the same commit differ in $key"
done
expect tag "$(value tag "$(compute pr-7)" | sed 's/$/.1001.2/')" "$attempt_two" "the second attempt"
[ "$(value tag "$attempt_one")" != "$(value tag "$attempt_two")" ] || fail "two attempts share one identity"
ok "the same commit gives the same number; in a run only its run and attempt differ"

# 4. Local builds.
hash="$(git -C "$repo" rev-parse --short=7 HEAD)"
out="$(compute local)"
expect patch 10001 "$out" "a local build"
expect version "0.3.10001-local+$hash" "$out" "a clean local build"
echo untracked > "$repo/untracked.txt"
expect version "0.3.10001-local+$hash" "$(compute local)" "a local build with only an untracked file"
echo changed > "$repo/file.txt"
expect version "0.3.10001-local+$hash.dirty" "$(compute local)" "a local build with an uncommitted change"
expect version "0.3.1-pre-release+$hash" "$(compute dev)" "a dev build of a changed working tree"
git -C "$repo" checkout -q -- file.txt
rm "$repo/untracked.txt"
ok "a local build is 0.3.10001-local+$hash, and +$hash.dirty with uncommitted changes"

# 5. The 10000 guard: 9999 more commits reach height 10000.
{
  for ((n = 1; n <= 9999; n++)); do
    printf 'commit refs/heads/main\ncommitter t <t@example.invalid> 0 +0000\ndata 0\n'
    [ "$n" -gt 1 ] || printf 'from %s\n' "$(git -C "$repo" rev-parse HEAD)"
    printf '\n'
  done
} | git -C "$repo" fast-import --quiet
git -C "$repo" reset -q --hard main
if err="$(compute local 2>&1)"; then fail "height 10000 was accepted: $err"; fi
grep -q "bump the minor version in eng/version.props" <<< "$err" || fail "height 10000 failed without asking for a bump: $err"
expect height 9999 "$(compute '' '' HEAD~1)" "the commit before"
ok "height 10000 fails: ${err#compute-build-id: }"
props 0.4 bumped; commit "set 0.4"

# 6. The version file.
file="$work/version.json"
first="$(compute pr-7 "$file" HEAD)"
jq -e 'keys == ["hash", "height", "major_minor"]' "$file" > /dev/null \
  || fail "the version file holds other fields than the number: $(cat "$file")"
commit e
second="$(compute working "$file" HEAD)"
for key in height patch hash; do
  [ "$(value "$key" "$first")" = "$(value "$key" "$second")" ] \
    || fail "second run's $key is $(value "$key" "$second"), the first run's was $(value "$key" "$first")"
done
hash="$(jq -r .hash "$file")"
expect version "0.4.0-pr-7+$hash" "$first" "the first run"
expect version "0.4.0-working+$hash" "$second" "the second run"
expect version "0.4.10000-local+$hash" "$(compute local "$file" HEAD)" "a local run of the file"
ok "the version file $(jq -c . "$file") gives $(value version "$first") -> $(value version "$second")"
jq -n '{major_minor: "0.1", day: 2526, time: 31672, combined: 109154872, hash: "abcdef0"}' > "$work/old.json"
out="$(compute working "$work/old.json" HEAD 2> /dev/null)"
expect version "0.4.1-working+$(git -C "$repo" rev-parse --short=7 HEAD)" "$out" "a commit whose file has no height"
[ "$(jq -c '[.major_minor, .height]' "$work/old.json")" = '["0.4",1]' ] || fail "the clock-scheme file was not rewritten: $(cat "$work/old.json")"
ok "a version file of the clock scheme counts as missing: $(value version "$out")"

# 7. The given commit's own hash and height.
parent="$(git -C "$repo" rev-parse HEAD~1)"
out="$(compute pr-7 "$work/own.json" "$parent")"
expect hash "$(git -C "$repo" rev-parse --short=7 "$parent")" "$out" "the given commit"
expect height 0 "$out" "the given commit"
ok "the hash and height are the given commit's own ($(value version "$out"))"

# Pull request identities (#319): the pull request, run and attempt, with the tested commit as the
# hash, and no release number taken: two pull requests and a retry give three identities and no registry write.
head_commit="$(git -C "$repo" rev-parse HEAD)"
# Two merges of the same head into two different bases, as GitHub makes them.
merge_on() { git -C "$repo" commit-tree -p "$1" -p "$head_commit" -m "merge into $1" "$head_commit^{tree}"; }
merged_one="$(merge_on "$(git -C "$repo" rev-parse HEAD~1)")"
merged_two="$(merge_on "$(git -C "$repo" rev-parse HEAD~2)")"
tags_before="$(git -C "$repo" tag --list)"
cp "$file" "$work/file-before.json"
twelve="$(in_run 1001 1 "$merged_one" pr-12 "$file" HEAD)"
retry="$(in_run 1001 2 "$merged_one" pr-12 "$file" HEAD)"
thirteen="$(in_run 1002 1 "$merged_one" pr-13 "$file" HEAD)"
expect version "0.4.0-pr-12.1001.1+$hash.tested-${merged_one:0:7}" "$twelve" "pull request 12"
expect version "0.4.0-pr-12.1001.2+$hash.tested-${merged_one:0:7}" "$retry" "its retry"
expect version "0.4.0-pr-13.1002.1+$hash.tested-${merged_one:0:7}" "$thirteen" "pull request 13"
expect tested "$merged_one" "$twelve" "the tested merge in the build's evidence"
expect hash "$hash" "$twelve" "the number's own hash"
# The same head tested on another base: the same number and head hash, another tested merge, another identity.
rebased="$(in_run 1001 1 "$merged_two" pr-12 "$file" HEAD)"
expect version "0.4.0-pr-12.1001.1+$hash.tested-${merged_two:0:7}" "$rebased" "the same head on another base"
[ "$(value version "$rebased")" != "$(value version "$twelve")" ] || fail "two tested merges of one head share an identity"
# A run that tested the head itself carries no second hash.
expect version "0.4.0-pr-12.1001.1+$hash" "$(in_run 1001 1 "$(git -C "$repo" rev-parse "$hash")" pr-12 "$file" HEAD)" "the head tested itself"
[ "$(printf '%s\n' "$(value tag "$twelve")" "$(value tag "$retry")" "$(value tag "$thirteen")" | sort -u | wc -l | tr -d ' ')" = 3 ] \
  || fail "the pull request identities are not distinct"
for out in "$twelve" "$retry" "$thirteen"; do expect patch 0 "$out" "a pull request build's patch is the commit's, not a new number"; done
[ "$(git -C "$repo" tag --list)" = "$tags_before" ] || fail "a pull request build created a tag"
cmp -s "$file" "$work/file-before.json" || fail "a pull request build changed the commit's number"
for env in "GITHUB_RUN_ID=1" "GITHUB_RUN_ATTEMPT=1" "GITHUB_RUN_ID=0 GITHUB_RUN_ATTEMPT=1" "GITHUB_RUN_ID=1 GITHUB_RUN_ATTEMPT=x" "CI=true" \
  "GITHUB_RUN_ID=1 GITHUB_RUN_ATTEMPT=1" "GITHUB_RUN_ID=1 GITHUB_RUN_ATTEMPT=1 TESTED_COMMIT=abc1234" "TESTED_COMMIT=$merged_one"; do
  # shellcheck disable=SC2086 # the variables, as separate assignments
  if env -u CI -u GITHUB_RUN_ID -u GITHUB_RUN_ATTEMPT -u TESTED_COMMIT $env GITHUB_OUTPUT='' "$repo/eng/compute-build-id.sh" pr-12 > /dev/null 2>&1; then
    fail "a pull request build with $env was accepted"
  fi
done
for channel in pr- pr-00 pr-x pr-12a; do
  if compute "$channel" > /dev/null 2>&1; then fail "the channel $channel was accepted"; fi
done
# pr-0 is a probe build (.github/actions/ci-proof-plan/probe.py), not a pull request: the same version on every launch.
probe_one="$(in_run 1001 1 "$merged_one" pr-0 "$file" HEAD)"
expect version "0.4.0-pr-0+$hash" "$probe_one" "a probe build in a run"
# Another launch of the same commit on the same tested merge, in another run and attempt: the identical output.
[ "$(in_run 1002 2 "$merged_one" pr-0 "$file" HEAD)" = "$probe_one" ] || fail "two probe launches of one commit differ"
# A launch on another tested merge keeps the version and tag, and names its own tested merge.
probe_two="$(in_run 1002 2 "$merged_two" pr-0 "$file" HEAD)"
for key in version tag patch hash channel; do
  expect "$key" "$(value "$key" "$probe_one")" "$probe_two" "a probe launch on another tested merge"
done
expect tested "$merged_one" "$probe_one" "the first probe launch's tested merge"
expect tested "$merged_two" "$probe_two" "the second probe launch's tested merge"
expect version "0.4.0-pr-0+$hash" "$(env -u GITHUB_RUN_ID -u GITHUB_RUN_ATTEMPT -u TESTED_COMMIT CI=true GITHUB_OUTPUT='' "$repo/eng/compute-build-id.sh" pr-0 "$file" HEAD)" "a probe build in CI"
expect version "0.4.10000-local+$hash" "$(in_run 1001 1 "$merged_one" local "$file" HEAD)" "a local build in a run"
expect version "0.4.0-working+$hash" "$(in_run 1001 1 "$merged_one" working "$file" HEAD)" "a working build in a run"
# Windows names (eng/build-install-layout.sh): the version names the folder versions/<version> and the entry
# denice-v<version>-<rid>.exe. With the longest identity GitHub gives (a 19-digit run, a 3-digit attempt) both stay valid
# Windows file names: only digits, letters, '.', '-' and '+', no trailing dot, at most 255 characters each.
longest="$(in_run 9223372036854775807 100 "$merged_one" pr-99999 "$file" HEAD)"
for name in "$(value version "$longest")" "denice-v$(value version "$longest")-win-arm64.exe"; do
  [[ $name =~ ^[0-9A-Za-z.+-]+$ && $name != *. && ${#name} -le 255 ]] || fail "'$name' is not a valid Windows file name"
done
ok "pull request builds name the pull request, run and attempt and take no release number: $(value tag "$twelve")"

# 8. Release first.
released="$(compute dev "$file" "$parent" 0.2.41-internal)"
expect version "0.2.41-pre-release+$(git -C "$repo" rev-parse --short=7 "$parent")" "$released" "release first"
[ "$(jq -c '[.major_minor, .height]' "$file")" = '["0.2",41]' ] || fail "the file was not rewritten from the release"
expect tag 0.2.41 "$(compute '' "$work/main.json" "$parent" 0.2.41-pre-release)" "a main build of the released commit"
old="$(compute dev "$work/old-release.json" "$parent" 0.1.109154872-internal)"
expect version "0.1.109154872-pre-release+$(git -C "$repo" rev-parse --short=7 "$parent")" "$old" "a release of the clock scheme"
[ "$(jq -c '[.major_minor, .height]' "$work/old-release.json")" = '["0.1",109154872]' ] || fail "the clock-scheme release's file"
ok "a release of the clock scheme keeps its number: $(value version "$old")"
if compute dev "$work/bad.json" "$parent" v0.2-internal > /dev/null 2>&1; then
  fail "a release tag that is not MAJOR.MINOR.<number>[-channel] was accepted"
fi
ok "release first: 0.2.41-internal -> $(value version "$released")"

# 9. A shallow clone.
git clone -q --depth 1 "file://$repo" "$work/shallow"
if GITHUB_OUTPUT='' "$work/shallow/eng/compute-build-id.sh" '' > /dev/null 2>&1; then fail "a shallow clone was accepted"; fi
ok "a shallow clone is refused"

# 10. A supplied number.
out="$(DENICE_HEIGHT=37 DENICE_HASH=abcdef0 GITHUB_OUTPUT='' "$work/shallow/eng/compute-build-id.sh" fast)"
expect version "0.4.37-internal+abcdef0" "$out" "a supplied number in a shallow clone"
expect patch 10037 "$(DENICE_HEIGHT=37 DENICE_HASH=abcdef0 compute local)" "a supplied number on a local build"
ok "a supplied number keeps its height and hash on another channel: $(value version "$out")"

# 11. No git: +local only outside CI.
nogit="$work/nogit"
mkdir -p "$nogit/eng"
cp "$here/compute-build-id.sh" "$here/version.props" "$here/version.compute.targets" "$nogit/eng/"
export GIT_CEILING_DIRECTORIES="$work"
out="$(env -u CI GITHUB_OUTPUT='' "$nogit/eng/compute-build-id.sh" local)"
expect version "$(value tag "$out")+local" "$out" "a local build without git"
if CI=true GITHUB_OUTPUT='' "$nogit/eng/compute-build-id.sh" local > /dev/null 2>&1; then fail "the script stamped +local in CI"; fi
if command -v dotnet > /dev/null; then
  printf '<Project>\n  <Import Project="eng/version.props" />\n  <Import Project="eng/version.compute.targets" />\n  <Target Name="Show" DependsOnTargets="DeniceResolveVersion">\n    <Message Importance="high" Text="version=$(DeniceVersion)" />\n  </Target>\n</Project>\n' \
    > "$nogit/probe.proj"
  out="$(cd "$nogit" && env -u CI -u GITHUB_OUTPUT dotnet msbuild probe.proj -t:Show -nologo -v:m)" || fail "the MSBuild mirror failed without git outside CI: $out"
  grep -q "version=$(value tag "$(env -u CI GITHUB_OUTPUT='' "$nogit/eng/compute-build-id.sh" local)")+local" <<< "$out" \
    || fail "the MSBuild mirror without git is not the script's +local version: $out"
  if out="$(cd "$nogit" && CI=true dotnet msbuild probe.proj -t:Show -nologo -v:m)"; then fail "the MSBuild mirror stamped +local in CI: $out"; fi
  grep -q "stamped +local" <<< "$out" || fail "the MSBuild mirror failed in CI without saying why: $out"
  ok "without git a local build is +local; in CI the script and the MSBuild mirror refuse it"
else
  ok "without git a local build is +local; in CI the script refuses it (the MSBuild mirror was not checked: no .NET SDK)"
fi
unset GIT_CEILING_DIRECTORIES
