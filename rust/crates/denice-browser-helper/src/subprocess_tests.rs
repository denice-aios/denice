// Copyright (c) Denice.ai. All rights reserved.

//! Tests for `subprocess` (kept in their own file so coverage counts only product code, as on the .NET side).

use super::*;

#[test]
fn the_api_version_is_the_pinned_cef_major() {
    let path = PathBuf::from(env!("CARGO_MANIFEST_DIR")).join("../../../Directory.Packages.props");
    let props = std::fs::read_to_string(&path).unwrap_or_else(|e| unreachable!("{}: {e}", path.display()));
    let pinned = format!("<DeniceCefVersion>{}.", CEF_API_VERSION / 100);
    assert!(props.contains(&pinned), "Directory.Packages.props does not pin CEF {}", CEF_API_VERSION / 100);
}

#[test]
fn a_missing_library_is_reported_with_its_path() {
    let library = PathBuf::from("/nonexistent/CEF/libcef");
    let error = run(&library, &[OsString::from("denice-browser-helper"), OsString::from("--type=renderer")])
        .err()
        .unwrap_or_else(|| unreachable!("a missing library cannot run"));
    assert!(matches!(&error, SubprocessError::LoadLibrary(path, _) if *path == library), "{error}");
    assert!(error.to_string().contains("/nonexistent/CEF/libcef"), "{error}");
}

#[test]
fn every_failure_explains_itself() {
    let messages = [
        SubprocessError::MissingFunction("cef_execute_process", "not exported".to_owned()).to_string(),
        SubprocessError::NotACefProcess.to_string(),
    ];
    assert!(messages[0].contains("cef_execute_process"), "{}", messages[0]);
    assert!(messages[1].contains("only the browser starts this program"), "{}", messages[1]);
}

#[test]
fn the_arguments_reach_cef_in_its_own_form() {
    let args = MainArgs::new(&[OsString::from("helper"), OsString::from("--type=renderer")])
        .unwrap_or_else(|e| unreachable!("{e}"));
    assert!(!args.as_ptr().is_null());
}
