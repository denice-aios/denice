// R13: every `Checks:` doc line names one requirement by a moniker of the valid format, on a test or any other function;
// one moniker per line, the line repeated for each requirement. Doc lines that do not start with `Checks:` are not read.

/// Checks: tabs-r3
#[test]
fn one_requirement() {}

/// Duplicate addresses reopen as separate tabs.
///
/// Checks: tabs-r3
/// Checks: restore-all-browser-tabs-r12
#[test]
fn two_requirements_on_two_lines() {}

/// Checks: tabs-r3, tabs-r4
#[test]
fn two_requirements_on_one_line() {}

/// Checks: Tabs_R3
#[test]
fn upper_case_and_underscore() {}

/// Checks: tabs
#[test]
fn no_requirement_number() {}

/// Checks: tabs-r
#[test]
fn no_number_after_r() {}

/// Checks: tabs--r3
/// Checks: -r3
#[test]
fn empty_parts() {}

/// Checks:
#[test]
fn nothing_named() {}

#[doc = "Checks: tabs r3"]
#[test]
fn written_as_a_doc_attribute() {}

/// Checks: tabs-r3
fn not_a_test() {}

/// Checks: TABS-R3
fn not_a_test_with_an_invalid_moniker() {}

/// What this function checks: tabs, in prose; the line does not start with `Checks:`.
/// checks: lower-case is not the Checks line either.
fn prose() {}

fn main() {
    not_a_test();
    not_a_test_with_an_invalid_moniker();
    prose();
}
