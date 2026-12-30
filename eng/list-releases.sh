#!/usr/bin/env bash
# GitHub's list of Denice's published releases as Denice and install.sh read it: every page (so frequent internal builds
# from fast never push the newest pre-release or release off the list), drafts, the "release-list" holder release, the
# "ci-mirror" release (CI's copies of pinned outside downloads, eng/download-pinned.sh) and every "ci-accepted-<run>-
# <attempt>" holder (the unpublished drafts work-complete keeps accepted UAT in, eng/work/release.py KEPT_HOLDER; left
# out by name too, so a holder is never on the list even if it were published) left out, each release with only the
# fields Denice and install.sh read. The release job signs and publishes it as the release
# list, and checks a release against it before publishing (eng/release-check/check.sh).
#
# Usage: eng/list-releases.sh <owner/repo>
# Requires: gh (GH_TOKEN), jq.
set -euo pipefail

[ "$#" -eq 1 ] || { echo "usage: list-releases.sh <owner/repo>" >&2; exit 2; }
gh api --paginate --slurp "repos/$1/releases?per_page=100" \
  | jq 'add | [.[] | select(.draft | not)
        | select(.tag_name != "release-list" and .tag_name != "ci-mirror" and (.tag_name | startswith("ci-accepted-") | not))
        | {tag_name, draft, prerelease, assets: [.assets[] | {name, size, browser_download_url}]}]'
