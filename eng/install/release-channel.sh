# Sourced by the published-release proofs (eng/install/test-release-update.sh, eng/install/test-real-install.sh). Its
# PowerShell twin is eng/windows/release-channel.ps1; eng/install/test-release-channel.sh holds both to one table of
# channels.
#
# Which update channel a release's own users are on (Tim, 2026-12-02): "A user is on main (published) by default, can be
# invited into dev and fast. ... users do not get fast if they are only on dev, they only get dev or main (a higher main
# with more features should include any existing dev drops)."

# update_channel_of <tag>: the updates.channel setting of the users a release is for: internal for fast (0.1.N-internal),
# pre-release for dev (0.1.N-pre-release), nothing for main (0.1.N): the default, stable.
# Any other tag is on no release channel and fails.
update_channel_of() {
  case "$1" in
    *-internal) echo internal ;;
    *-pre-release) echo pre-release ;;
    *-*) echo "release-channel: $1 is on no release channel" >&2; return 1 ;;
    *) echo "" ;;
  esac
}

# can_update_from <tag-B> <tag-A>: whether a user who gets release B can have release A installed before it, so A is a
# fair start for proving the update to B: for main, an earlier main; for dev, an earlier dev or main; for fast, an earlier
# fast (a Denice that knows the internal channel; the internal channel is the only one that offers B).
can_update_from() {
  case "$1" in
    *-internal) case "$2" in *-internal) return 0 ;; esac ;;
    *-pre-release) case "$2" in *-pre-release) return 0 ;; *-*) ;; *) return 0 ;; esac ;;
    *-*) ;;
    *) case "$2" in *-*) ;; *) return 0 ;; esac ;;
  esac
  return 1
}

# without_background_updates <program> [args...]: runs the installed Denice with its background update check off and on
# the release's own channel ($CHANNEL, when set), through the route the running version supports. A version with the
# update controls on its command line (updates.enabled kept for one run, updates.channel from the command line) gets
# them there. An older published version refuses those options and the run ends with exit 1 (its background check, which
# its settings.yaml keeps off, starts and is cancelled as the command ends); it then runs again as before, on the controls
# its settings.yaml holds (which the proofs write before they install it). Its output and error output are
# the run's. When DENICE_CONTROLS_FILE names a file, the controls that worked (none for an older version) are written
# there, for a run the proof starts another way (a login shell).
without_background_updates() {
  local program="$1"; shift
  local controls=(--updates.enabled false) out err status=0
  [ -z "${CHANNEL:-}" ] || controls+=(--updates.channel "$CHANNEL")
  out="$(mktemp)"; err="$(mktemp)"
  "$program" "$@" "${controls[@]}" > "$out" 2> "$err" || status=$?
  if [ "$status" -ne 0 ] && grep -qF -- '--updates.enabled' "$err"; then
    rm -f "$out" "$err"
    [ -z "${DENICE_CONTROLS_FILE:-}" ] || : > "$DENICE_CONTROLS_FILE"
    "$program" "$@"
    return
  fi
  [ -z "${DENICE_CONTROLS_FILE:-}" ] || printf '%s ' "${controls[@]}" > "$DENICE_CONTROLS_FILE"
  cat "$out"; cat "$err" >&2; rm -f "$out" "$err"
  return "$status"
}
