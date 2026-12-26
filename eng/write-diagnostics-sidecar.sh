#!/usr/bin/env bash
# Copyright (c) Denice.ai. All rights reserved.
# Writes a diagnostics run's identity sidecar, diagnostics-<os>.json, beside its .mp4 and .txt (docs/
# feature-release-tracking-spec.html, "How do we know the recording shows this change?": "Identity sidecar.
# run-diagnostics.sh writes diagnostics-<os>.json: OS, RID, script path, script git blob id, features, version run, run,
# attempt, event, pull request head (not the temporary merge commit), checkout commit, recording sha256, result.").
# eng/run-diagnostics.sh calls it once per recording, whether the run passed or not; eng/check-recording.py reads it.
#
# The fields (one JSON object):
#   os, rid            the system and target recorded, as eng/run-diagnostics.sh names them
#   script             the script's repository path, such as diagnostics/graphics-crash.yaml
#   script_blob        the git blob id of the script that ran (git hash-object of the file, so a script changed after the
#                      commit is named by what ran)
#   features           the Feature issue numbers the script names in its top-level "features: [<issue number>, ...]"
#                      line; [] when it names none
#   version            the version the install layout holds, its one versions/<version> folder
#   run_id, run_attempt, event
#                      GITHUB_RUN_ID, GITHUB_RUN_ATTEMPT and GITHUB_EVENT_NAME; null outside GitHub Actions
#   head_sha           the build's head commit: on a pull_request event the pull request's head, read from the event
#                      payload (pull_request.head.sha), never GitHub's temporary merge commit; otherwise the checkout
#   checkout_sha       the commit checked out where the recording ran (git rev-parse HEAD)
#   tree_sha           that checkout's source tree (git rev-parse HEAD^{tree}): what was built, which the release compares
#                      with its own before it publishes the recording
#   recording_sha256   the SHA-256 of the recording; null when the run left no recording
#   result             PASS or FAIL, the .txt's RESULT
# JSON is written and read with Perl's core JSON::PP and Digest::SHA: eng/run-diagnostics.sh already needs Perl on every
# system it records on, and the Windows GPU runner has no Python or jq of its own.
#
# Usage: eng/write-diagnostics-sidecar.sh <sidecar> <os> <rid> <repository> <repository-script> <install-layout> <recording> <PASS|FAIL>
set -euo pipefail

[ $# -eq 8 ] || { echo "usage: $0 <sidecar> <os> <rid> <repository> <repository-script> <install-layout> <recording> <PASS|FAIL>" >&2; exit 2; }
SIDECAR="$1" OS="$2" RID="$3" REPOSITORY="$4" NAME="$5" LAYOUT="$6" RECORDING="$7" RESULT="$8"
case "$RESULT" in PASS|FAIL) ;; *) echo "write-diagnostics-sidecar: the result is PASS or FAIL, not '$RESULT'" >&2; exit 2 ;; esac
[ -f "$REPOSITORY/$NAME" ] || { echo "write-diagnostics-sidecar: no repository script at '$NAME' in $REPOSITORY" >&2; exit 2; }

versions=()
for folder in "$LAYOUT"/versions/*/; do
  [ -d "$folder" ] && versions+=("$(basename "$folder")")
done
[ ${#versions[@]} -eq 1 ] || {
  echo "write-diagnostics-sidecar: the layout $LAYOUT holds ${#versions[@]} versions (${versions[*]:-none}), not exactly one" >&2
  exit 2
}

# Git Bash on Windows: GitHub gives the event payload's path in Windows form, which Git Bash's Perl reads in its own.
# shellcheck source=eng/windows-paths.sh
source "$(dirname "${BASH_SOURCE[0]}")/windows-paths.sh"
event_path="${GITHUB_EVENT_PATH:-}"
if $windows && [ -n "$event_path" ]; then event_path="$(cygpath -u "$event_path")"; fi

# Each git call is its own command, so set -e stops the script when one fails.
script_blob="$(git -C "$REPOSITORY" hash-object -- "$NAME")"
checkout="$(git -C "$REPOSITORY" rev-parse HEAD)"
tree="$(git -C "$REPOSITORY" rev-parse 'HEAD^{tree}')"

# The sidecar appears whole or not at all.
trap 'rm -f "$SIDECAR.partial"' EXIT
SIDECAR_OS="$OS" SIDECAR_RID="$RID" SIDECAR_SCRIPT="$NAME" SIDECAR_SCRIPT_FILE="$REPOSITORY/$NAME" \
SIDECAR_SCRIPT_BLOB="$script_blob" SIDECAR_VERSION="${versions[0]}" SIDECAR_CHECKOUT="$checkout" SIDECAR_TREE="$tree" \
SIDECAR_RECORDING="$RECORDING" SIDECAR_RESULT="$RESULT" SIDECAR_EVENT_PATH="$event_path" \
  perl -MJSON::PP -MDigest::SHA -e '
    use strict;
    use warnings;
    sub fail { print STDERR "write-diagnostics-sidecar: $_[0]\n"; exit 2 }
    sub number { my ($name) = @_; my $value = $ENV{$name}; return undef unless defined $value && $value ne "";
      $value =~ /^[0-9]+$/ or fail("$name is not a number: $value"); return 0 + $value }

    # features: [<issue number>, ...], the one form the spec gives ("features: [410] at the top of the YAML").
    my $script = $ENV{SIDECAR_SCRIPT};
    open my $in, "<", $ENV{SIDECAR_SCRIPT_FILE} or fail("cannot read $script: $!");
    my @lines = grep { /^features\s*:/ } <$in>;
    close $in;
    @lines <= 1 or fail("$script names features " . scalar(@lines) . " times, not once");
    my @features;
    if (@lines) {
      $lines[0] =~ /^features:[ \t]*\[[ \t]*((?:[1-9][0-9]*[ \t]*,[ \t]*)*[1-9][0-9]*)?[ \t]*\][ \t]*(?:#.*)?\r?\n?$/
        or fail("$script names its Features as features: [<issue number>, ...], not: $lines[0]");
      @features = map { 0 + $_ } split /[ \t]*,[ \t]*/, ($1 // "");
    }

    my $event = $ENV{GITHUB_EVENT_NAME};
    $event = undef if defined $event && $event eq "";
    my $head = $ENV{SIDECAR_CHECKOUT};
    if (defined $event && $event eq "pull_request") {
      my $path = $ENV{SIDECAR_EVENT_PATH};
      $path ne "" or fail("a pull_request event has no GITHUB_EVENT_PATH");
      open my $payload, "<:raw", $path or fail("cannot read the event payload $path: $!");
      local $/;
      my $data = decode_json(<$payload>);
      $head = $data->{pull_request}{head}{sha} // "";
      $head =~ /^[0-9a-f]{40}(?:[0-9a-f]{24})?$/ or fail("the event payload $path has no pull_request.head.sha");
    }

    my $recording = $ENV{SIDECAR_RECORDING};
    my $sha256 = -f $recording ? Digest::SHA->new(256)->addfile($recording, "b")->hexdigest : undef;

    my %sidecar = (
      os => $ENV{SIDECAR_OS}, rid => $ENV{SIDECAR_RID}, script => $script, script_blob => $ENV{SIDECAR_SCRIPT_BLOB},
      features => \@features, version => $ENV{SIDECAR_VERSION}, run_id => number("GITHUB_RUN_ID"),
      run_attempt => number("GITHUB_RUN_ATTEMPT"), event => $event, head_sha => $head,
      checkout_sha => $ENV{SIDECAR_CHECKOUT}, tree_sha => $ENV{SIDECAR_TREE}, recording_sha256 => $sha256, result => $ENV{SIDECAR_RESULT},
    );
    print JSON::PP->new->canonical->pretty->encode(\%sidecar);
  ' > "$SIDECAR.partial"
mv "$SIDECAR.partial" "$SIDECAR"
