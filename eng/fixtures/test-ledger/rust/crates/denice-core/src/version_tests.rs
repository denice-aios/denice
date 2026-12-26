//! Checks: an inner doc line names nothing.

#[test]
fn higher_height_wins() {
    let text = "/// Checks: inside-a-string-r1 is not a doc line";
    let brace = '{';
    assert!(!text.is_empty() && brace == '{');
}

/// A release outranks its own pre-release.
///
/// Checks: version-r1
/// Checks: version-r2
#[test]
fn release_outranks_its_own_pre_release() {}

// An ordinary comment between the doc lines and the function does not detach them.
mod nested {
    #[doc = "Checks: version-r3"]
    #[test]
    fn deep() {
        let _raw = r#"} mod not_a_module { #[test] fn not_a_test() {} }"#;
    }
}
