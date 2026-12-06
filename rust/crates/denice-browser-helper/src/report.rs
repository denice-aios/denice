// Copyright (c) Denice.ai. All rights reserved.

//! How the helper reports that it could not run CEF's process. The browser sees only the process's exit code, and on
//! Windows the helper has no console, so the reason goes to standard error and also into the browser's log file: CEF
//! passes the browser's `--log-file` to each of its processes.

use std::ffi::OsString;
use std::io::Write;
use std::path::PathBuf;

/// The exit code when the helper cannot run CEF's process. It is not one of Chromium's own small result codes (CEF's
/// `cef_resultcode_t`, where 1 is `RESULT_CODE_KILLED`), so the browser's report of the process's end tells the helper's
/// failure apart from Chromium's.
pub const EXIT_FAILED: i32 = 100;

/// The switch that names the browser's log file on each of CEF's processes' command lines.
const LOG_FILE_SWITCH: &str = "--log-file=";

/// Reports `message` on standard error and in the browser's log file, if the command line names one; returns
/// [`EXIT_FAILED`].
pub fn failure(args: &[OsString], message: &str) -> i32 {
    let line = format!("denice-browser-helper (exit code {EXIT_FAILED}): {message}");
    eprintln!("{line}");
    if let Some(log) = log_file(args) {
        let written = std::fs::OpenOptions::new()
            .create(true)
            .append(true)
            .open(&log)
            .and_then(|mut file| writeln!(file, "{line}"));
        if let Err(e) = written {
            eprintln!("denice-browser-helper: cannot write to the browser's log file {}: {e}", log.display());
        }
    }
    EXIT_FAILED
}

/// The browser's log file that `args` names, if any.
fn log_file(args: &[OsString]) -> Option<PathBuf> {
    args.iter().find_map(|arg| arg.to_str()?.strip_prefix(LOG_FILE_SWITCH).map(PathBuf::from))
}

#[cfg(test)]
#[path = "report_tests.rs"]
mod tests;
