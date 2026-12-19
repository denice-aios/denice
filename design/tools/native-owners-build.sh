#!/bin/bash
# usage: native-owners-build.sh <worktree> <outdir> <pr> <rules> [rids...]
# Builds the pushed head checked out in <worktree>, one RID at a time (the build slots limit how many .NET builds run at
# once on this machine), with one SARIF log per production project, and records which commit and rules the logs supply
# in <outdir>/build.json for design/tools/native-owners.py.
set -u
export PATH="$HOME/.cargo/bin:$PATH"
REPO=$1; OUT=$2; PR=$3; RULES=$4; shift 4
RIDS=${*:-osx-arm64 win-x64 linux-x64}
cd "$REPO"
[ -z "$(git status --porcelain --untracked-files=no)" ] || { echo "worktree has changes"; exit 1; }
BRANCH=$(git branch --show-current); SHA=$(git rev-parse HEAD)
git fetch -q origin "$BRANCH" && [ "$(git rev-parse origin/$BRANCH)" = "$SHA" ] || { echo "$BRANCH at $SHA is not the pushed head"; exit 1; }
COMMON="Composition Abstractions Boundaries CrossPlatform Desktop Desktop.Native Engine Runtime Scripting Settings Updates Yaml"
mkdir -p "$OUT"
for rid in $RIDS; do
  case $rid in
    osx-*) OSP="CrossPlatform.MacOS CrossPlatform.MacOS.Native CrossPlatform.Posix CrossPlatform.Posix.Native";;
    win-*) OSP="CrossPlatform.Windows CrossPlatform.Windows.Native";;
    linux-*) OSP="CrossPlatform.Linux CrossPlatform.Linux.Native CrossPlatform.Posix CrossPlatform.Posix.Native";;
  esac
  mkdir -p "$OUT/$rid"
  echo "== $rid full chain $(date +%T)"
  dotnet build src/Denice.Runtime/Denice.Runtime.csproj -c Release -p:DenicePlatformRid=$rid -nologo -v:q > "$OUT/$rid/_chain.log" 2>&1 || { echo "chain FAILED $rid"; tail -30 "$OUT/$rid/_chain.log"; exit 1; }
  for p in $COMMON $OSP; do
    a=Denice.$p
    dotnet build src/$a/$a.csproj -c Release --no-dependencies --no-incremental -p:DenicePlatformRid=$rid -p:ErrorLog="$OUT/$rid/$a.sarif" -nologo -v:q > "$OUT/$rid/$a.log" 2>&1 || { echo "FAILED $rid $a"; tail -20 "$OUT/$rid/$a.log"; exit 1; }
  done
  echo "== $rid done $(date +%T)"
done
printf '{"pr": %s, "branch": "%s", "commit": "%s", "srcTree": "%s", "rules": "%s", "repo": "%s"}\n' "$PR" "$BRANCH" "$SHA" "$(git rev-parse HEAD:src)" "$RULES" "$(pwd -P)" > "$OUT/build.json"
echo "== all done $(date +%T)"
