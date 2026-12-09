// Copyright (c) Denice.ai. All rights reserved.

//! The browser helper, `CEF/denice-browser-helper` in a version folder (`.exe` on Windows). The browser names it as
//! CEF's subprocess program, so CEF starts it for each of the browser's own processes (the web page processes, and the
//! graphics process when Chromium's graphics run as their own process). Its job is `CefExecuteProcess` with the
//! version's own CEF library; no .NET loads in it. Run as the graphics process with Denice's announcement switch, it
//! first announces itself to Denice (`announce`). Denice's startup programs (the loader and the entry) are not involved.

// A Windows GUI program: CEF's processes open no console window. Other targets ignore the attribute.
#![windows_subsystem = "windows"]

mod announce;
mod report;
mod subprocess;

use std::ffi::OsString;

fn main() {
    let args: Vec<OsString> = std::env::args_os().collect();
    denice_core::platform::exit_process(run(&args));
}

fn run(args: &[OsString]) -> i32 {
    let helper = match denice_core::platform::running_program() {
        Ok(path) => path,
        Err(e) => return report::failure(report::Step::OwnPath, &format!("cannot find this program's own path: {e}")),
    };
    let Some(library) = denice_core::platform::browser_library_beside_helper(&helper) else {
        let message = format!("{} is not in a version folder's browser helper place", helper.display());
        return report::failure(report::Step::Place, &message);
    };
    match announce::requested(args).and_then(|asked| asked.map_or(Ok(()), |a| announce::send(&a, std::process::id()))) {
        Ok(()) => {}
        Err(e) => report::note(&e.to_string()),
    }
    match subprocess::run(&library, args) {
        Ok(code) => code,
        Err(e) => report::failure(e.step(), &e.to_string()),
    }
}
