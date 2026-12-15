#!/usr/bin/env bash
# Tests eng/compute-build-id.sh, the one owner of the Denice version, in a scratch git repository:
#   1. The height is the number of first-parent commits since the commit that set <DeniceMajorMinor> in
#      eng/version.props; a merge counts once; another change to eng/version.props does not reset it.
#   2. A new minor starts the height again at 0, also when it is not committed yet.
#   3. The same commit gives the same version on every run.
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
compute() { GITHUB_OUTPUT='' "$repo/eng/compute-build-id.sh" "$@"; }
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

# 3. The same commit gives the same version.
[ "$(compute pr-7)" = "$(compute pr-7)" ] || fail "two runs of the same commit differ"
ok "the same commit gives the same version"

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
