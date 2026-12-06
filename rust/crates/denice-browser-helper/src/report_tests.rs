// Copyright (c) Denice.ai. All rights reserved.

//! Tests for `report` (kept in their own file so coverage counts only product code, as on the .NET side).

use super::*;

fn temporary_log(name: &str) -> PathBuf {
    let log = std::env::temp_dir().join(format!("denice-browser-helper-{name}-{}.log", std::process::id()));
    let _ = std::fs::remove_file(&log);
    log
}

#[test]
fn a_failure_is_appended_to_the_browsers_log_file_with_its_own_exit_code() {
    let log = temporary_log("append");
    std::fs::write(&log, "earlier line\n").unwrap_or_else(|e| unreachable!("{e}"));
    let switch = format!("{LOG_FILE_SWITCH}{}", log.display());
    let args = [OsString::from("helper"), OsString::from("--type=renderer"), OsString::from(switch)];

    let code = failure(&args, "cannot load the browser library");

    let text = std::fs::read_to_string(&log).unwrap_or_else(|e| unreachable!("{e}"));
    let _ = std::fs::remove_file(&log);
    assert_eq!(code, EXIT_FAILED);
    assert_eq!(text, "earlier line\ndenice-browser-helper (exit code 100): cannot load the browser library\n");
}

#[test]
fn without_a_log_file_the_failure_still_has_its_own_exit_code() {
    let args = [OsString::from("helper"), OsString::from("--type=renderer")];
    assert_eq!(log_file(&args), None);
    assert_eq!(failure(&args, "no log"), EXIT_FAILED);
}
