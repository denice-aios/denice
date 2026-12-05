// Copyright (c) Denice.ai. All rights reserved.

//! The browser helper, `CEF/denice-browser-helper` in a version folder (`.exe` on Windows). The browser names it as
//! CEF's subprocess program, so CEF starts it for each of the browser's own processes (the web page processes). Its only
//! job is `CefExecuteProcess` with the version's own CEF library; no .NET loads in it. Denice's startup programs (the
//! loader and the entry) are not involved.

// A Windows GUI program: CEF's processes open no console window. Other targets ignore the attribute.
#![windows_subsystem = "windows"]

mod subprocess;

use std::ffi::OsString;

fn main() {
    let args: Vec<OsString> = std::env::args_os().collect();
    denice_core::platform::exit_process(run(&args));
}

fn run(args: &[OsString]) -> i32 {
    let helper = match denice_core::platform::running_program() {
        Ok(path) => path,
        Err(e) => return report(&format!("cannot find this program's own path: {e}")),
    };
    let Some(library) = denice_core::platform::browser_library_beside_helper(&helper) else {
        return report(&format!("{} is not in a version folder's browser helper place", helper.display()));
    };
    match subprocess::run(&library, args) {
        Ok(code) => code,
        Err(e) => report(&e.to_string()),
    }
}

/// The exit code when the helper cannot run CEF's process.
const EXIT_FAILED: i32 = 1;

fn report(message: &str) -> i32 {
    eprintln!("denice-browser-helper: {message}");
    EXIT_FAILED
}
