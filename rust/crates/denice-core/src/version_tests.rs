// Copyright (c) Denice.ai. All rights reserved.

//! Tests for `version` (kept in their own file so coverage counts only product code, as on the .NET side).

use super::Version;

fn v(text: &str) -> Version {
    text.parse().unwrap_or_else(|e| unreachable!("{e}"))
}

#[test]
fn higher_height_wins() {
    assert!(v("0.2.42-pre-release+abcdef0") > v("0.2.41-pre-release+732fc53"));
}

#[test]
fn release_outranks_its_own_pre_release() {
    assert!(v("0.1.5") > v("0.1.5-pre-release+aaaaaaa"));
}

#[test]
fn higher_minor_wins_over_higher_patch() {
    assert!(v("0.2.1-pre-release+a") > v("0.1.999999999-pre-release+b"));
}

#[test]
fn releases_numbered_before_the_height_order_below_the_height_minor() {
    assert!(v("0.2.0-pre-release+aaaaaaa") > v("0.1.109154872-pre-release+bbbbbbb"));
    assert!(v("0.2.0") > v("0.1.109154872"));
}

#[test]
fn a_local_build_outranks_every_release_of_its_minor() {
    assert!(v("0.2.10000-local+aaaaaaa") > v("0.2.9999+bbbbbbb"));
}

#[test]
fn same_version_different_hash_is_ordered_but_not_equal() {
    let a = v("0.1.7-pre-release+aaaaaaa");
    let b = v("0.1.7-pre-release+bbbbbbb");
    assert_ne!(a, b);
    assert!(a < b);
}

#[test]
fn display_round_trips() {
    for text in ["0.2.41-pre-release+732fc53", "0.2.10041-local+732fc53.dirty"] {
        assert_eq!(v(text).to_string(), text);
    }
}

#[test]
fn a_pull_request_identity_is_a_version_its_retry_outranks() {
    // eng/compute-build-id.sh pr-<number> in CI: -pr-<number>.<run>.<attempt>, +<head hash>.tested-<tested merge>.
    let text = "0.2.49-pr-12.90000000001.1+abc1234.tested-def5678";
    assert_eq!(v(text).to_string(), text);
    assert!(v("0.2.49-pr-12.90000000001.2+abc1234.tested-def5678") > v(text));
    assert!(v("0.2.49+abc1234") > v("0.2.49-pr-12.90000000001.2+abc1234.tested-def5678"));
}

#[test]
fn rejects_non_versions() {
    assert!("versions".parse::<Version>().is_err());
    assert!("0.1.5.partial".parse::<Version>().is_err());
}

#[test]
fn this_build_has_a_valid_version() {
    assert!(Version::of_this_build().is_ok());
}

#[test]
fn only_the_local_channel_is_a_local_build() {
    assert!(v("0.1.7-local+aaaaaaa").is_local());
    assert!(v("0.2.10007-local+aaaaaaa.dirty").is_local());
    assert!(v("0.0.0-local+local").is_local());
    assert!(!v("0.1.7-pre-release+aaaaaaa").is_local());
    assert!(!v("0.1.7+aaaaaaa").is_local());
}
