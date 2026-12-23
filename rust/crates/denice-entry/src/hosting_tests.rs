// Copyright (c) Denice.ai. All rights reserved.

//! Tests for `hosting` (kept in their own file so coverage counts only product code, as on the .NET side).

use super::*;

#[test]
fn missing_runtime_is_reported_before_loading_anything() {
    let dir = tempfile::tempdir().unwrap_or_else(|e| unreachable!("{e}"));
    let request = HostRequest { host_path: Path::new("/x/denice-entry"), version_dir: dir.path(), args: &[] };
    assert!(matches!(run(&request), Err(HostError::MissingRuntime(_))));
}

#[test]
fn missing_host_resolver_is_reported() {
    let dir = tempfile::tempdir().unwrap_or_else(|e| unreachable!("{e}"));
    std::fs::write(dir.path().join(RUNTIME_ASSEMBLY), b"not really").unwrap_or_else(|e| unreachable!("{e}"));
    let request = HostRequest { host_path: Path::new("/x/denice-entry"), version_dir: dir.path(), args: &[] };
    assert!(matches!(run(&request), Err(HostError::LoadHostResolver(..))));
}

#[test]
fn nul_in_an_argument_is_refused() {
    let dir = tempfile::tempdir().unwrap_or_else(|e| unreachable!("{e}"));
    std::fs::write(dir.path().join(RUNTIME_ASSEMBLY), b"x").unwrap_or_else(|e| unreachable!("{e}"));
    let args = [OsString::from("a\0b")];
    let request = HostRequest { host_path: Path::new("/x/denice-entry"), version_dir: dir.path(), args: &args };
    assert!(matches!(run(&request), Err(HostError::InvalidText(_))));
}

#[test]
fn only_a_browser_command_preloads_the_browser_library() {
    let dir = Path::new("/v");
    for (args, preloads) in [
        (vec!["gui", "--recording.outputPath", "x.mp4"], true),
        (vec!["version"], false),
        (vec![], false),
        (vec!["settings", "gui"], false),
    ] {
        let args: Vec<OsString> = args.into_iter().map(OsString::from).collect();
        let request = HostRequest { host_path: Path::new("/x/denice-entry"), version_dir: dir, args: &args };
        assert_eq!(request.browser_library_path(), preloads.then(|| dir.join(platform::browser_library())), "{args:?}");
    }
}

#[test]
fn a_browser_library_that_cannot_load_is_reported_and_the_start_goes_on() {
    let dir = tempfile::tempdir().unwrap_or_else(|e| unreachable!("{e}"));
    let args = [OsString::from("gui")];
    let request = HostRequest { host_path: Path::new("/x/denice-entry"), version_dir: dir.path(), args: &args };
    std::fs::write(dir.path().join(RUNTIME_ASSEMBLY), b"x").unwrap_or_else(|e| unreachable!("{e}"));
    assert!(preload(&request).is_empty());
    // The start goes on past the failed preload, to loading the host resolver.
    assert!(matches!(run(&request), Err(HostError::LoadHostResolver(..))));
}

#[test]
fn the_shared_libraries_load_first_in_their_order_then_the_browser_library() {
    let dir = Path::new("/v");
    let shared: Vec<PathBuf> = platform::shared_libraries().iter().map(|library| dir.join(library)).collect();
    for (args, browser) in [(vec!["gui"], true), (vec!["version"], false)] {
        let args: Vec<OsString> = args.into_iter().map(OsString::from).collect();
        let request = HostRequest { host_path: Path::new("/x/denice-entry"), version_dir: dir, args: &args };
        let expected: Vec<PathBuf> =
            shared.iter().cloned().chain(browser.then(|| dir.join(platform::browser_library()))).collect();
        assert_eq!(request.preload_paths(), expected, "{args:?}");
    }
}
