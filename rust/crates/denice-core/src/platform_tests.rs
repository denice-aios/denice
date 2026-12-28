// Copyright (c) Denice.ai. All rights reserved.

//! Tests for `platform` (kept in their own file so coverage counts only product code, as on the .NET side).

use super::*;
use std::path::Path;

#[test]
fn this_platform_is_one_of_the_six_released() {
    let six = ["osx-arm64", "osx-x64", "win-arm64", "win-x64", "linux-arm64", "linux-x64"];
    assert!(six.contains(&rid()), "{}", rid());
    if let Some(expected) = std::env::var_os("DENICE_EXPECT_RID") {
        assert_eq!(expected, rid(), "Rust tests ran on the wrong target");
    }
}

#[test]
fn entry_name_matches_the_release_naming_convention() {
    let name = entry_file_name("0.1.108430176-pre-release+732fc53");
    assert_eq!(name, format!("denice-v0.1.108430176-pre-release+732fc53-{}{}", rid(), exe_suffix()));
}

#[test]
fn loader_program_is_named_denice() {
    assert_eq!(loader_program_name(), format!("denice{}", exe_suffix()));
}

#[test]
fn the_loader_artifact_is_the_app_on_macos_and_the_program_elsewhere() {
    let expected = if cfg!(target_os = "macos") { "Denice.app".to_owned() } else { loader_program_name() };
    assert_eq!(loader_artifact_name(), expected);
}

#[test]
fn the_install_root_is_found_from_the_loader_program() {
    let root = Path::new("/home/user/Denice");
    let program = loader_program_in(&root.join(loader_artifact_name()));
    assert_eq!(loader_artifact_of(&program), Some(root.join(loader_artifact_name())));
    let home = Path::new("/home/user");
    let expected =
        if cfg!(target_os = "macos") { home.join("Library/Application Support/Denice") } else { root.to_path_buf() };
    assert_eq!(data_root_for(&program, Some(home), false), Some(expected));
    assert!(program.ends_with(loader_program_name()));
}

#[test]
fn a_local_build_keeps_its_versions_beside_its_app() {
    let root = Path::new("/home/user/code/denice/.private/local/build");
    let program = loader_program_in(&root.join(loader_artifact_name()));
    assert_eq!(data_root_for(&program, Some(Path::new("/home/user")), true), Some(root.to_path_buf()));
}

#[test]
fn a_path_that_is_not_a_loader_program_has_no_loader_artifact() {
    // Climbing from a wrong path once renamed the system temp folder; such paths must be refused.
    let root = Path::new("/tmp/x/Denice");
    assert_eq!(loader_artifact_of(&root.join("Denice.app")), None);
    assert_eq!(loader_artifact_of(&root.join("something-else")), None);
    assert_eq!(
        loader_artifact_of(&Path::new("/var/folders/T/x/y").join(loader_program_name())).is_some(),
        !cfg!(target_os = "macos")
    );
    assert!(is_loader_artifact(&root.join(loader_artifact_name())));
    assert!(!is_loader_artifact(Path::new("/var/folders/T")));
}

#[test]
fn the_browser_helper_finds_its_versions_library() {
    let version_dir = Path::new("/home/user/Denice/versions/0.1.5");
    let helper = version_dir.join(browser_helper());
    assert_eq!(browser_library_beside_helper(&helper), Some(version_dir.join(browser_library())));
}

#[test]
fn a_macos_helper_variant_finds_the_same_library() {
    // Chromium starts a variant app beside the base one, at the same depth (only macOS has variants; the rule is the
    // same everywhere).
    let version_dir = Path::new("/home/user/Denice/versions/0.1.5");
    let depth = Path::new(browser_helper()).components().count();
    let mut variant = version_dir.join("CEF");
    for _ in 1..depth - 1 {
        variant.push("variant");
    }
    variant.push("Denice Helper (Renderer)");
    assert_eq!(browser_library_beside_helper(&variant), Some(version_dir.join(browser_library())));
}

#[test]
fn a_program_outside_the_helpers_place_has_no_browser_library() {
    let depth = Path::new(browser_helper()).components().count();
    let mut elsewhere = std::path::PathBuf::from("/home/user/Denice/versions/0.1.5/other");
    for _ in 1..depth {
        elsewhere.push("x");
    }
    assert_eq!(browser_library_beside_helper(&elsewhere), None);
    assert_eq!(browser_library_beside_helper(Path::new("x")), None);
}

#[test]
fn a_missing_browser_library_does_not_load() {
    assert!(load_library(Path::new("/nonexistent/CEF/libcef")).is_err());
}

#[test]
fn a_protocol_path_in_a_version_folder_uses_this_oss_separator() {
    let version_dir = Path::new("versions").join("0.1.5");
    let file = version_file(&version_dir, "CEF/sub/libcef");
    assert_eq!(file, version_dir.join("CEF").join("sub").join("libcef"));
    let text = file.to_string_lossy();
    let expected = ["versions", "0.1.5", "CEF", "sub", "libcef"].join(std::path::MAIN_SEPARATOR_STR);
    assert_eq!(text, expected);
}
