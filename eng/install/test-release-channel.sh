#!/usr/bin/env bash
# Tests the channel rule the published-release proofs use, in both of its forms against ONE table: the bash one
# (eng/install/release-channel.sh, for macOS and Linux) and the PowerShell one (eng/windows/release-channel.ps1, for
# Windows). It also holds the channel names to the values Denice's updates.channel setting accepts
# (src/Denice.Updates/UpdateSettings.cs), so the proofs never set a channel Denice would refuse.
#
# Usage: eng/install/test-release-channel.sh
# Requires: pwsh (PowerShell 7).
set -euo pipefail

HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
PS_RULE="$HERE/../windows/release-channel.ps1"
SETTINGS="$HERE/../../src/Denice.Updates/UpdateSettings.cs"
# shellcheck source=eng/install/release-channel.sh
. "$HERE/release-channel.sh"

passed=0
die() { printf '  FAIL %s\n' "$*" >&2; exit 1; }
ok() { passed=$((passed + 1)); printf '  ok   %s\n' "$*"; }
command -v pwsh > /dev/null || die "pwsh (PowerShell 7) is required to test eng/windows/release-channel.ps1"
pwsh_rule() { pwsh -NoProfile -NonInteractive -Command ". '$PS_RULE'; $1"; }

# tag -> the updates.channel its users are on ("" = the default, stable; "error" = on no release channel)
CHANNELS="0.1.300-internal=internal 0.1.300-pre-release=pre-release 0.1.300= 0.1.300-working=error 0.1.300-pr-12=error"
for row in $CHANNELS; do
  tag="${row%%=*}"; want="${row#*=}"
  if [ "$want" = error ]; then
    if out="$(update_channel_of "$tag" 2>&1)"; then die "bash: $tag was given a channel: '$out'"; fi
    grep -qF "$tag is on no release channel" <<< "$out" || die "bash: $tag was refused for another reason: $out"
    if out="$(pwsh_rule "Get-DeniceUpdateChannel '$tag'" 2>&1)"; then die "PowerShell: $tag was given a channel: '$out'"; fi
    grep -qF "$tag is on no release channel" <<< "$out" || die "PowerShell: $tag was refused for another reason: $out"
  else
    got="$(update_channel_of "$tag")" || die "bash: $tag was refused"
    [ "$got" = "$want" ] || die "bash: $tag -> '$got', expected '$want'"
    got="$(pwsh_rule "Get-DeniceUpdateChannel '$tag'")" || die "PowerShell: $tag was refused"
    [ "$got" = "$want" ] || die "PowerShell: $tag -> '$got', expected '$want'"
  fi
  ok "$tag: channel '${want}' in bash and PowerShell"
done

# B A -> whether a user who gets B can have A installed before it
STARTS="
0.1.300 0.1.200 yes
0.1.300 0.1.200-pre-release no
0.1.300 0.1.200-internal no
0.1.300-pre-release 0.1.200-pre-release yes
0.1.300-pre-release 0.1.200 yes
0.1.300-pre-release 0.1.200-internal no
0.1.300-internal 0.1.200-internal yes
0.1.300-internal 0.1.200-pre-release no
0.1.300-internal 0.1.200 no
0.1.300-working 0.1.200 no
"
while read -r b a want; do
  [ -n "$b" ] || continue
  if can_update_from "$b" "$a"; then got=yes; else got=no; fi
  [ "$got" = "$want" ] || die "bash: can a user of $b start from $a? $got, expected $want"
  got="$(pwsh_rule "if (Test-DeniceCanUpdateFrom '$b' '$a') { 'yes' } else { 'no' }")"
  [ "$got" = "$want" ] || die "PowerShell: can a user of $b start from $a? $got, expected $want"
  ok "a user of $b can start from $a: $want, in bash and PowerShell"
done <<< "$STARTS"

# The channel names are values updates.channel accepts.
grep -qF 'internal const string InternalChannel = "internal";' "$SETTINGS" || die "UpdateSettings.cs no longer names the internal channel 'internal'"
grep -qF 'internal const string PreReleaseChannel = "pre-release";' "$SETTINGS" || die "UpdateSettings.cs no longer names the pre-release channel 'pre-release'"
ok "internal and pre-release are values of updates.channel (UpdateSettings.cs)"

echo "release-channel: $passed cases passed"
