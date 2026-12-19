# denice
The Denice AIOS Engine

The `denice` executable for macOS (arm64, x64), Windows (x64, arm64) and Linux (arm64, x64). `denice version` prints
the version it was built with.

## Running alpha builds

Alpha releases are signed with a self-signed certificate, so macOS Gatekeeper and Windows SmartScreen warn on
first launch. See [Running the alpha (self-signed) builds](docs/running-alpha-builds.md) for the one-time steps
to trust and run them on macOS, Windows, and Linux.

## Building from source

`eng/devsetup.sh run gui` (`eng\devsetup.ps1 run gui` on Windows) builds the real app from your checkout and starts it.
See [Build and run Denice from source](docs/building-locally.md).

## Branches and what each one runs

Work lands on `working`, the default branch, and is promoted upward. By default each branch runs:

| Branch | Audience | Runs by default |
|---|---|---|
| `main` | public releases | everything `fast` runs |
| `dev` | beta releases | everything `fast` runs |
| `fast` | internal releases | everything `working` runs, plus the macOS builds and tests (`osx-arm64`, `osx-x64`, with their coverage and the osx-arm64 GPU tests), the macOS devsetup and Rust checks, and the Windows GPU tests (`gpu-windows`) |
| `working` | default branch, quick merges | the Windows and Linux builds and tests (`win-x64`, `win-arm64`, `linux-x64`, `linux-arm64`, with their coverage) and the Linux GPU tests (`gpu-linux`), plus the repository checks and the Windows and Linux devsetup and Rust checks |

A job that already passed for the same source is not run again: a later branch reuses its saved result. The list of
jobs and their branches is `.github/ci-units.yml`.

### Adding jobs to one pull request

To run more than the defaults on one pull request, put a line like this in the pull request's description:

```
CI: +osx-arm64 +osx-x64 +gpu-windows
```

The names are the probe tool's system names: `osx-arm64`, `osx-x64`, `win-x64`, `win-arm64`, `linux-x64`,
`linux-arm64`, `gpu-linux` and `gpu-windows`. Each adds that system's build, tests and coverage, and the devsetup and
Rust checks that run on its machine (`osx-arm64` adds the macOS ones); a GPU name adds its GPU tests and its x64 build. A name the branch already runs changes nothing. An unknown name fails the run with the list of
valid names. Set the line when the work needs it, for example when it changes GPU code. Editing the line on an open pull
request starts a run that runs only what the change added; everything that already passed is reused. Editing anything
else in the description, or the title, runs nothing. A job run because of the line saves the same result as when a
branch runs it by default, so `fast`, `dev` and `main` reuse it.

Test coverage is gated independently for each of the six OS and CPU targets: macOS x64, macOS arm64, Windows x64,
Windows arm64, Linux x64 and Linux arm64. Runs combine only within the same target and the same source; coverage from
one target never counts toward another. Every branch enforces the same numeric floors: 75% for the aggregate, for the
Windows and Linux implementations on both architectures and for the macOS implementation on macOS x64. The macOS
implementation on macOS arm64 is held to a temporary 65.39% floor. Restoring 75% is tracked in issues [#81](https://github.com/denice-aios/denice/issues/81) and [#25](https://github.com/denice-aios/denice/issues/25) (macOS arm64).
