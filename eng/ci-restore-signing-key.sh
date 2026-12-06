#!/usr/bin/env bash
# CI-only: materialize the strong-name key material from GitHub secrets into eng/signing/local/ (git-ignored), exactly
# where eng/signing.props looks for it, so no MSBuild overrides are needed (decision no-committed-keys).
#
# Usage: eng/ci-restore-signing-key.sh public|private
#   public   every build (pull request, merge queue, push; #87, Tim: "Make the fix, as part of 87."): the public key only,
#            so the build is public-signed. Its assembly identity, the public-key tokens of its references and its
#            InternalsVisibleTo keys are then the same as a fully signed build's; only the signature blob is left empty.
#            Sets DENICE_REQUIRE_PUBLIC_KEY so a build that lost the key fails instead of building with no identity.
#   private  push builds only: the public key AND the private strong-name key, so the build is fully strong-name signed
#            as today. Sets DENICE_REQUIRE_SIGNED so CI never ships unsigned.
#
# The public key is its OWN secret (decision ci-three-secret-slots, updated 2026-08-06): Tim ruled to STORE the public
# material as a secret rather than build a deriver tool, so nothing is derived from the private key here.
#
# Env:
#   DENICE_STRONGNAME_PUBLICKEY  = base64 of the 576-hex strong-name public-key blob (the .publickey file); both modes
#   DENICE_STRONGNAME_SNK        = base64 of the .snk (the same key eng/generate-dev-keys mints locally); private only
#   GITHUB_ENV                   = set by GitHub Actions; the require flag is appended to it
# Requires openssl and xxd on PATH (present on macOS, Linux, and Windows Git bash runners), so the per-OS jobs share
# one path. No .NET run, no deriver.
set -euo pipefail

OUT="eng/signing/local"

# require_secret <name> <why>: a missing secret is a hard failure, never a silently unsigned build.
require_secret() {
  if [ -z "${!1:-}" ]; then
    echo "::error::$1 is empty — $2" >&2
    exit 1
  fi
}

# restore_public: the hex public-key blob (read by signing.props for InternalsVisibleTo) and the same blob as binary
# (the key file the compiler public-signs with; it reads a binary public-key blob, not hex).
restore_public() {
  require_secret DENICE_STRONGNAME_PUBLICKEY "the strong-name public key is a required secret (decision ci-three-secret-slots)."
  mkdir -p "$OUT"
  printf '%s' "$DENICE_STRONGNAME_PUBLICKEY" | openssl base64 -d -A > "$OUT/denice-strongname.publickey"
  tr -d '[:space:]' < "$OUT/denice-strongname.publickey" | xxd -r -p > "$OUT/denice-strongname-public.snk"
  if [ ! -s "$OUT/denice-strongname-public.snk" ]; then
    echo "::error::the strong-name public key did not decode to a key blob." >&2
    exit 1
  fi
}

# restore_private: the private strong-name key (push builds only).
restore_private() {
  require_secret DENICE_STRONGNAME_SNK "CI cannot produce a signed build (decision no-committed-keys)."
  printf '%s' "$DENICE_STRONGNAME_SNK" | openssl base64 -d -A > "$OUT/denice-strongname.snk"
}

: "${GITHUB_ENV:?eng/ci-restore-signing-key.sh is CI-only: GITHUB_ENV is not set}"
case "${1:-}" in
  public)
    restore_public
    echo "DENICE_REQUIRE_PUBLIC_KEY=true" >> "$GITHUB_ENV"
    echo "Strong-name public key materialized into $OUT (git-ignored): this build is public-signed."
    ;;
  private)
    restore_public
    restore_private
    echo "DENICE_REQUIRE_SIGNED=true" >> "$GITHUB_ENV"
    echo "Strong-name key + public key materialized into $OUT (git-ignored): this build is strong-name signed."
    ;;
  *)
    echo "usage: eng/ci-restore-signing-key.sh public|private" >&2
    exit 2
    ;;
esac
