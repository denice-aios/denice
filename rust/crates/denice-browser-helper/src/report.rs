// Copyright (c) Denice.ai. All rights reserved.

//! How the helper reports that it could not run CEF's process. The browser sees only the process's exit code, and on
//! Windows the helper has no console, so each step that can fail has its own exit code (CI reads it from the browser's
//! report of the page process's end); the reason also goes to standard error.

/// A step of the helper that can fail before CEF's process runs. Each has its own exit code, above Chromium's own small
/// result codes (CEF's `cef_resultcode_t`, where 1 is `RESULT_CODE_KILLED`), so the browser's report tells them apart.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Step {
    /// Finding this program's own path.
    OwnPath = 100,
    /// Finding the version folder's CEF library from the helper's place in it.
    Place = 101,
    /// Loading the CEF library.
    LoadLibrary = 102,
    /// Finding a function the helper calls in the CEF library.
    Function = 103,
    /// Reading the command line CEF started the helper with.
    CommandLine = 104,
}

/// Reports `message` for `step` on standard error; returns the step's exit code.
pub fn failure(step: Step, message: &str) -> i32 {
    let code = step as i32;
    eprintln!("denice-browser-helper (exit code {code}): {message}");
    code
}

/// Reports `message` on standard error for a step that does not stop the helper.
pub fn note(message: &str) {
    eprintln!("denice-browser-helper: {message}");
}

#[cfg(test)]
#[path = "report_tests.rs"]
mod tests;
