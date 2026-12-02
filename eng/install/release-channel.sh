# Sourced by the published-release proofs (eng/install/test-release-update.sh, eng/install/test-real-install.sh). Its
# PowerShell twin is eng/windows/release-channel.ps1; eng/install/test-release-channel.sh holds both to one table.
#
# Which update channel a release's own users are on (Tim, 2026-12-02): "A user is on main (published) by default, can be
# invited into dev and fast. ... users do not get fast if they are only on dev, they only get dev or main (a higher main
# with more features should include any existing dev drops)."

# update_channel_of <tag>: the updates.channel setting of the users a release is for: internal for fast (0.1.N-internal),
# pre-release for dev (0.1.N-pre-release), nothing for main (0.1.N): the default, stable once a stable release exists.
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
