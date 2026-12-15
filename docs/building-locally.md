# Build and run Denice from source

One command builds the real app from your checkout, unsigned, and starts it:

    eng/devsetup.sh run gui          # macOS, Linux
    eng\devsetup.ps1 run gui         # Windows

It builds both halves with one version stamp (`eng/build-install-layout.sh`): the Rust loader and host, and Denice
Runtime. Then the loader starts the host, and the host loads .NET into its own address space, exactly as an installed
Denice starts. Any other arguments go to Denice the same way, e.g. `eng/devsetup.sh run version`.

## What it needs

    eng/devsetup.sh                  # check: what is here, what is missing, and what each gap blocks
    eng/devsetup.sh install          # adds what is missing

`install` puts each tool where its own installer puts it by default, in your home folder, with no administrator rights:
.NET in `~/.dotnet` (`%LOCALAPPDATA%\Microsoft\dotnet` on Windows), Rust in `~/.cargo` and `~/.rustup`. It never edits
your PATH, shell profile or `.env`; `check` finds tools in those folders even when they are not on your PATH. Tools that
need an administrator (the Xcode Command Line Tools, Git for Windows and the Visual Studio C++ build tools, Linux system
packages) are only checked: `check` prints the exact command to run.

The versions come from the same files CI installs from: `global.json` (.NET), `rust/rust-toolchain.toml` and
`rust/lints/denice_rules/rust-toolchain.toml` (Rust), and `eng/dev-tools.json` (the cargo tools and Zig).

## A local build stays on its own version

`run` builds into `.private/local/<rid>/` (ignored by git) with the version channel `local`, e.g.
`0.2.10041-local+abc1234`. The third number is the commit's height (the commits since `eng/version.props` set 0.2) plus
10000, so a local build outranks every release of its minor; the same commit always gets the same version, and
`+abc1234.dirty` marks a build of uncommitted changes. A local build:

- keeps its versions beside its own app, in `.private/local/<rid>/versions/`, on every platform. It never uses your
  installed Denice's folder (on macOS, `~/Library/Application Support/Denice`);
- never checks for or installs updates, so it is never replaced while you debug it;
- replaces its own version folder when you build the same version again, and stops if Denice is still running from it.

Settings stay shared with your installed Denice: both read the same `settings.yaml`.
