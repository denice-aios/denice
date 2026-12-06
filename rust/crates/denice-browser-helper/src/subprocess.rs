// Copyright (c) Denice.ai. All rights reserved.

//! Runs one of CEF's processes through CEF's C API: `cef_api_hash` selects the API version the browser's binding uses,
//! then `cef_execute_process` runs the process the command line names (`--type=...`) and returns its exit code. This is
//! the only module of the helper that calls native code, so it is the only one allowed `unsafe`.

#![allow(unsafe_code)]

use std::ffi::{OsString, c_char, c_int, c_void};
use std::fmt;
use std::path::{Path, PathBuf};

use crate::report::Step;

/// The CEF API version the browser's `CefGlue` binding selects (its `CEF_API_VERSION`): CEF 156. A test keeps it equal to
/// the pinned CEF (`DeniceCefVersion` in Directory.Packages.props).
pub const CEF_API_VERSION: c_int = 15600;

/// Why the helper could not run CEF's process.
#[derive(Debug)]
pub enum SubprocessError {
    /// The CEF library is missing or could not be loaded.
    LoadLibrary(PathBuf, String),
    /// The CEF library does not export a function the helper calls.
    MissingFunction(&'static str, String),
    /// An argument contains a NUL character and cannot be passed to CEF (CEF reads Windows's command line itself).
    #[cfg(not(windows))]
    InvalidArgument(OsString),
    /// The command line names no CEF process: the helper was not started by CEF.
    NotACefProcess,
}

impl fmt::Display for SubprocessError {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        match self {
            Self::LoadLibrary(path, why) => write!(f, "cannot load the browser library {}: {why}", path.display()),
            Self::MissingFunction(name, why) => write!(f, "the browser library has no {name}: {why}"),
            #[cfg(not(windows))]
            Self::InvalidArgument(text) => {
                write!(f, "cannot pass {} to CEF: it contains a NUL character", text.to_string_lossy())
            }
            Self::NotACefProcess => write!(f, "only the browser starts this program, for one of its own processes"),
        }
    }
}

impl SubprocessError {
    /// The helper's step that failed, which gives the helper's exit code.
    pub const fn step(&self) -> Step {
        match self {
            Self::LoadLibrary(..) => Step::LoadLibrary,
            Self::MissingFunction(..) => Step::Function,
            #[cfg(not(windows))]
            Self::InvalidArgument(_) => Step::CommandLine,
            Self::NotACefProcess => Step::CommandLine,
        }
    }
}

impl std::error::Error for SubprocessError {}

/// The value `cef_execute_process` returns for a command line that names no CEF process (the browser process itself).
const NOT_A_SUBPROCESS: c_int = -1;

/// Loads the CEF library at `library` and runs the CEF process `args` names; returns its exit code.
///
/// # Errors
/// Returns why CEF's process could not run; once it runs, every outcome is its exit code.
pub fn run(library: &Path, args: &[OsString]) -> Result<i32, SubprocessError> {
    let main_args = MainArgs::new(args)?;
    let cef = denice_core::platform::load_library(library)
        .map_err(|e| SubprocessError::LoadLibrary(library.to_path_buf(), e.to_string()))?;
    // SAFETY: cef_api_hash has exactly this signature (include/capi/cef_api_hash.h, CEF 156).
    let api_hash: libloading::Symbol<'_, ApiHashFn> = unsafe { cef.get(b"cef_api_hash\0") }
        .map_err(|e| SubprocessError::MissingFunction("cef_api_hash", e.to_string()))?;
    // SAFETY: cef_execute_process has exactly this signature (include/capi/cef_app_capi.h, CEF 156).
    let execute: libloading::Symbol<'_, ExecuteProcessFn> = unsafe { cef.get(b"cef_execute_process\0") }
        .map_err(|e| SubprocessError::MissingFunction("cef_execute_process", e.to_string()))?;
    // SAFETY: selects the API version before any other CEF call, as the browser's binding does; the returned hash is
    // CEF's own static string and is not kept.
    let _ = unsafe { api_hash(CEF_API_VERSION, 0) };
    // SAFETY: the arguments outlive the call; no application and no Windows sandbox information are passed (the browser
    // runs CEF without the sandbox).
    let code = unsafe { execute(main_args.as_ptr(), std::ptr::null_mut(), std::ptr::null_mut()) };
    if code == NOT_A_SUBPROCESS { Err(SubprocessError::NotACefProcess) } else { Ok(code) }
}

type ApiHashFn = unsafe extern "C" fn(version: c_int, entry: c_int) -> *const c_char;
type ExecuteProcessFn =
    unsafe extern "C" fn(args: *const MainArgsC, application: *mut c_void, windows_sandbox_info: *mut c_void) -> c_int;

/// CEF's `cef_main_args_t` on Windows: the program's module handle (CEF reads the command line itself).
#[cfg(windows)]
#[repr(C)]
struct MainArgsC {
    instance: *mut c_void,
}

/// CEF's `cef_main_args_t` on macOS and Linux: the program's argument count and vector.
#[cfg(not(windows))]
#[repr(C)]
struct MainArgsC {
    argc: c_int,
    argv: *mut *mut c_char,
}

/// The program's arguments in CEF's form, with the buffers they point into.
struct MainArgs {
    native: MainArgsC,
    #[cfg(not(windows))]
    _strings: Vec<std::ffi::CString>,
    #[cfg(not(windows))]
    _pointers: Vec<*mut c_char>,
}

impl MainArgs {
    #[cfg(windows)]
    #[allow(clippy::unnecessary_wraps)]
    fn new(_args: &[OsString]) -> Result<Self, SubprocessError> {
        // SAFETY: a null name asks for this program's own module, which is always loaded.
        let instance = unsafe { windows_sys::Win32::System::LibraryLoader::GetModuleHandleW(std::ptr::null()) };
        Ok(Self { native: MainArgsC { instance } })
    }

    #[cfg(not(windows))]
    fn new(args: &[OsString]) -> Result<Self, SubprocessError> {
        use std::ffi::CString;
        use std::os::unix::ffi::OsStrExt;
        let strings = args
            .iter()
            .map(|arg| CString::new(arg.as_bytes()).map_err(|_| SubprocessError::InvalidArgument(arg.clone())))
            .collect::<Result<Vec<CString>, SubprocessError>>()?;
        let mut pointers: Vec<*mut c_char> = strings.iter().map(|text| text.as_ptr().cast_mut()).collect();
        pointers.push(std::ptr::null_mut());
        let count = c_int::try_from(strings.len())
            .map_err(|_| SubprocessError::InvalidArgument(OsString::from("too many arguments")))?;
        let native = MainArgsC { argc: count, argv: pointers.as_mut_ptr() };
        Ok(Self { native, _strings: strings, _pointers: pointers })
    }

    fn as_ptr(&self) -> *const MainArgsC {
        &raw const self.native
    }
}

#[cfg(test)]
#[path = "subprocess_tests.rs"]
mod tests;
