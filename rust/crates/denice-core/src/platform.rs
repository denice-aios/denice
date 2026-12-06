// Copyright (c) Denice.ai. All rights reserved.

//! Platform facts. This is the only module in the Rust code that branches on the target OS or architecture
//! (the Rust counterpart of the C# rule that OS branching lives only in the cross-platform layer).

use crate::protocol::ENTRY_PREFIX;
use crate::version::Version;
use std::path::{Path, PathBuf};

/// The .NET runtime identifier of this build's target (the same names the release files use).
#[must_use]
pub const fn rid() -> &'static str {
    RID
}

#[cfg(all(target_os = "macos", target_arch = "aarch64"))]
const RID: &str = "osx-arm64";
#[cfg(all(target_os = "macos", target_arch = "x86_64"))]
const RID: &str = "osx-x64";
#[cfg(all(target_os = "windows", target_arch = "aarch64"))]
const RID: &str = "win-arm64";
#[cfg(all(target_os = "windows", target_arch = "x86_64"))]
const RID: &str = "win-x64";
#[cfg(all(target_os = "linux", target_arch = "aarch64"))]
const RID: &str = "linux-arm64";
#[cfg(all(target_os = "linux", target_arch = "x86_64"))]
const RID: &str = "linux-x64";

/// The executable file suffix on this platform (`.exe` on Windows, empty elsewhere).
#[must_use]
pub const fn exe_suffix() -> &'static str {
    EXE_SUFFIX
}

#[cfg(windows)]
const EXE_SUFFIX: &str = ".exe";
#[cfg(not(windows))]
const EXE_SUFFIX: &str = "";

/// The file name of the .NET host resolver library that a self-contained Denice Runtime ships beside itself.
#[must_use]
pub const fn hostfxr_file_name() -> &'static str {
    HOSTFXR
}

#[cfg(windows)]
const HOSTFXR: &str = "hostfxr.dll";
#[cfg(target_os = "macos")]
const HOSTFXR: &str = "libhostfxr.dylib";
#[cfg(target_os = "linux")]
const HOSTFXR: &str = "libhostfxr.so";

/// The browser library's path in a version folder on this platform (eng/loader-protocol.json, `browser.library`).
#[must_use]
pub const fn browser_library() -> &'static str {
    BROWSER_LIBRARY
}

#[cfg(windows)]
const BROWSER_LIBRARY: &str = crate::protocol::BROWSER_LIBRARY_WIN;
#[cfg(target_os = "macos")]
const BROWSER_LIBRARY: &str = crate::protocol::BROWSER_LIBRARY_OSX;
#[cfg(target_os = "linux")]
const BROWSER_LIBRARY: &str = crate::protocol::BROWSER_LIBRARY_LINUX;

/// The browser helper's path in a version folder on this platform (eng/loader-protocol.json, `browser.helper`).
#[must_use]
pub const fn browser_helper() -> &'static str {
    BROWSER_HELPER
}

#[cfg(windows)]
const BROWSER_HELPER: &str = crate::protocol::BROWSER_HELPER_WIN;
#[cfg(target_os = "macos")]
const BROWSER_HELPER: &str = crate::protocol::BROWSER_HELPER_OSX;
#[cfg(target_os = "linux")]
const BROWSER_HELPER: &str = crate::protocol::BROWSER_HELPER_LINUX;

/// The browser library of the version folder a browser helper program belongs to. The helper sits at
/// [`browser_helper`] in its version folder; on macOS Chromium also starts the same program as a variant app beside it
/// (`Denice Helper (Renderer).app/Contents/MacOS/Denice Helper (Renderer)`), at the same depth in the same folder. `None`
/// when the program is not at that depth under the helper's folder.
#[must_use]
pub fn browser_library_beside_helper(helper_program: &Path) -> Option<PathBuf> {
    let helper = Path::new(browser_helper());
    let version_dir = helper_program.ancestors().nth(helper.components().count())?;
    let place = helper.components().next()?;
    let in_place = helper_program.strip_prefix(version_dir).ok()?.components().next()? == place;
    in_place.then(|| version_file(version_dir, browser_library()))
}

/// The file at `protocol_path` in `version_dir`. A path in eng/loader-protocol.json separates its folders with `/`; each
/// becomes a separate component here, so the result uses this OS's own separator (Windows's `LoadLibraryExW` with
/// `LOAD_WITH_ALTERED_SEARCH_PATH` requires backslashes).
#[must_use]
pub fn version_file(version_dir: &Path, protocol_path: &str) -> PathBuf {
    let mut path = version_dir.to_path_buf();
    path.extend(protocol_path.split('/'));
    path
}

/// Loads a library of a version folder at `path`, such as the browser library (CEF) or a shared library the entry loads
/// first: on Windows the library's own folder is searched for its dependencies (for CEF, `chrome_elf.dll` and the rest
/// of `CEF/`). Its static initializers run on the calling thread.
///
/// # Errors
/// Returns why the library could not be loaded.
pub fn load_library(path: &Path) -> Result<libloading::Library, libloading::Error> {
    load_library_with_its_folder(path)
}

#[cfg(windows)]
#[allow(unsafe_code)]
fn load_library_with_its_folder(path: &Path) -> Result<libloading::Library, libloading::Error> {
    use libloading::os::windows::{LOAD_WITH_ALTERED_SEARCH_PATH, Library};
    // SAFETY: the library is from the version folder; loading runs its initializers on the calling thread.
    unsafe { Library::load_with_flags(path, LOAD_WITH_ALTERED_SEARCH_PATH) }.map(Into::into)
}

#[cfg(not(windows))]
#[allow(unsafe_code)]
fn load_library_with_its_folder(path: &Path) -> Result<libloading::Library, libloading::Error> {
    // SAFETY: the library is from the version folder; loading runs its initializers on the calling thread.
    unsafe { libloading::Library::new(path) }
}

/// The libraries the entry loads first, in order, by their path in a version folder on this platform
/// (eng/loader-protocol.json, `sharedLibraries`).
#[must_use]
pub const fn shared_libraries() -> &'static [&'static str] {
    SHARED_LIBRARIES
}

#[cfg(windows)]
const SHARED_LIBRARIES: &[&str] = &crate::protocol::SHARED_LIBRARIES_WIN;
#[cfg(target_os = "macos")]
const SHARED_LIBRARIES: &[&str] = &crate::protocol::SHARED_LIBRARIES_OSX;
#[cfg(target_os = "linux")]
const SHARED_LIBRARIES: &[&str] = &crate::protocol::SHARED_LIBRARIES_LINUX;

/// The loader program's file name: `denice`, or `denice.exe` on Windows (Tim, 16 November 2026).
#[must_use]
pub fn loader_program_name() -> String {
    format!("denice{}", exe_suffix())
}

/// What the install holds as "the loader" and what a newer version replaces as a whole: on macOS the app
/// `Denice.app` (pkg-697310396f74, "App beside versions"), elsewhere the loader program itself.
#[must_use]
pub fn loader_artifact_name() -> String {
    LOADER_ARTIFACT.map_or_else(loader_program_name, str::to_owned)
}

/// The loader program inside the loader artifact (`Denice.app/Contents/MacOS/denice` on macOS).
#[must_use]
pub fn loader_program_in(artifact: &Path) -> PathBuf {
    LOADER_ARTIFACT
        .map_or_else(|| artifact.to_path_buf(), |_| artifact.join(BUNDLE_PROGRAM_DIR).join(loader_program_name()))
}

/// The loader artifact (what a swap replaces) the running loader program belongs to: `Denice.app` on macOS, the
/// program itself elsewhere.
#[must_use]
///
/// Returns `None` unless the path really is a loader program: named `denice` (`denice.exe` on Windows) and, on macOS,
/// inside an app's `Contents/MacOS`. The swap renames this artifact, so a wrong path must never reach it (a wrong
/// path once made a test rename the system temp folder).
pub fn loader_artifact_of(loader_program: &Path) -> Option<PathBuf> {
    if loader_program.file_name()? != loader_program_name().as_str() {
        return None;
    }
    if LOADER_ARTIFACT.is_none() {
        return Some(loader_program.to_path_buf());
    }
    let macos = loader_program.parent()?;
    let contents = macos.parent()?;
    let app = contents.parent()?;
    let is_app = app.extension().is_some_and(|extension| extension == "app");
    (macos.file_name()? == "MacOS" && contents.file_name()? == "Contents" && is_app).then(|| app.to_path_buf())
}

/// The running program's real path. On macOS and Linux it resolves links (on macOS `current_exe()` returns the
/// `~/.local/bin/denice` link it was started through). On Windows it is left as is: Windows starts Denice through a
/// Start Menu shortcut, and resolving would turn the path into the `\\?\C:\...` form that .NET and users see.
///
/// # Errors
/// Returns the error if the program's own path cannot be found or resolved.
pub fn running_program() -> std::io::Result<PathBuf> {
    let path = std::env::current_exe()?;
    if cfg!(windows) { Ok(path) } else { std::fs::canonicalize(path) }
}

/// Whether `path` names a loader artifact: an `.app` on macOS, a file named `denice` / `denice.exe` elsewhere.
#[must_use]
pub fn is_loader_artifact(path: &Path) -> bool {
    if LOADER_ARTIFACT.is_some() {
        path.extension().is_some_and(|extension| extension == "app")
    } else {
        path.file_name().is_some_and(|name| name == loader_program_name().as_str())
    }
}

/// The folder that holds `versions/` for the running loader program. On macOS it is
/// `~/Library/Application Support/Denice` (Tim, pkg-494745156d56 macos-versions: "Application Support"), so `Denice.app`
/// can live anywhere; elsewhere it is the loader's own folder (the per-user install folder). A local build
/// ([`Version::is_local`], eng/devsetup.sh run) keeps its versions beside its own app on macOS too, never in the
/// installed Denice's folder.
#[must_use]
pub fn data_root_of(loader_program: &Path) -> Option<PathBuf> {
    let local_build = Version::of_this_build().is_ok_and(|version| version.is_local());
    data_root_for(loader_program, std::env::var_os("HOME").map(PathBuf::from).as_deref(), local_build)
}

/// [`data_root_of`] with the home folder (macOS only reads it) and whether this is a local build given.
#[must_use]
pub fn data_root_for(loader_program: &Path, home: Option<&Path>, local_build: bool) -> Option<PathBuf> {
    match LOADER_ARTIFACT {
        Some(_) if local_build => loader_artifact_of(loader_program)?.parent().map(Path::to_path_buf),
        Some(_) => home.map(|home| home.join(MAC_DATA_FOLDER)),
        None => loader_program.parent().map(Path::to_path_buf),
    }
}

/// Where macOS keeps Denice's versions, under the home folder.
const MAC_DATA_FOLDER: &str = "Library/Application Support/Denice";

#[cfg(target_os = "macos")]
const LOADER_ARTIFACT: Option<&str> = Some("Denice.app");
#[cfg(not(target_os = "macos"))]
const LOADER_ARTIFACT: Option<&str> = None;

/// Where a macOS app keeps its program.
const BUNDLE_PROGRAM_DIR: &str = "Contents/MacOS";

/// The versioned entry's file name: `denice-v<version>-<rid>`, `.exe` on Windows.
#[must_use]
pub fn entry_file_name(version: &str) -> String {
    format!("{ENTRY_PREFIX}{version}-{}{}", rid(), exe_suffix())
}

/// Ends this process with `code`, keeping the full exit code (32-bit on Windows, so a version's crash code reaches the
/// shell unchanged), and running the C runtime's exit handlers first. On Windows `std::process::exit` ends the process
/// without them, which loses whatever they flush (for example coverage data); the C runtime's own `exit` runs them.
pub fn exit_process(code: i32) -> ! {
    exit_through_c_runtime(code)
}

#[cfg(not(windows))]
fn exit_through_c_runtime(code: i32) -> ! {
    // On Unix the standard library already exits through the C runtime's `exit`.
    std::process::exit(code)
}

#[cfg(windows)]
#[allow(unsafe_code)]
fn exit_through_c_runtime(code: i32) -> ! {
    unsafe extern "C" {
        fn exit(code: std::ffi::c_int) -> !;
    }
    // SAFETY: the C runtime's exit runs the registered exit handlers and never returns.
    unsafe { exit(code) }
}

#[cfg(test)]
#[path = "platform_tests.rs"]
mod tests;
