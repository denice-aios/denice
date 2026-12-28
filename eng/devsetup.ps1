# Copyright (c) Denice.ai. All rights reserved.
#
# Denice's developer setup for Windows (eng/devsetup.sh is the macOS and Linux one, and documents the shared rules).
# Tim: "I'm okay with 2 setup scripts."
#
#   eng\devsetup.ps1 [check]               what is here, what is missing, and which step each gap blocks (the default;
#                                          changes nothing). Exit 0 only when nothing is missing.
#   eng\devsetup.ps1 install [group ...]   adds only what is missing; groups: dotnet, rust (rustup and the product's
#                                          toolchain: what a build needs), rust-checks (the custom rules' nightly and
#                                          the cargo tools: what eng/rust-checks.sh needs); default all. Then checks
#                                          again and exits 1 if anything is still missing. Also writes this
#                                          machine's build slots (below), except in GitHub Actions.
#   eng\devsetup.ps1 run [args ...]        builds the real app, unsigned, and starts it with the args, e.g. `run gui`:
#                                          eng/build-install-layout.sh (under Git Bash) builds both halves (the Rust
#                                          loader and host, Denice Runtime) with one version stamp, channel `local`,
#                                          into .private\local\<rid>; then the loader starts the host, which loads .NET
#                                          into its own address space. A local build never checks for updates.
#
# Where things go: each tool where its normal official installer puts it by default, with no administrator rights:
#   .NET SDK   Microsoft's dotnet-install.ps1 -JsonFile global.json, into its default %LOCALAPPDATA%\Microsoft\dotnet
#   Rust       rustup-init.exe with --no-modify-path, into rustup's default %USERPROFILE%\.cargo and .rustup
#              ($env:CARGO_HOME and $env:RUSTUP_HOME when set); the toolchains are `rustup toolchain install` in each
#              pinned folder; the cargo tools are their projects' prebuilt programs at the pins, SHA-256 checked,
#              into %USERPROFILE%\.cargo\bin (eng/install-cargo-tool.sh, under Git Bash)
# The same default places are searched, so a normal install is found even when it is not on PATH. devsetup never edits
# PATH, profiles or .env: what it finds goes on PATH for its own child processes only, and, in GitHub Actions, into
# $env:GITHUB_PATH for the job's later steps. Git for Windows, Python and the Visual Studio C++ build tools need an
# administrator or their own installer: they are checked only, and devsetup prints the exact command.
#
# Build slots (eng/build-slots/build-slots.targets): at most N .NET builds run at once on this machine, N =
# max(1, physical cores / 4), in %LOCALAPPDATA%\Denice\build-slots\count, which every checkout and worktree of the
# repository reads. install writes it; CI never gets one (no count file means no limit).
#
# The pins, each in ONE file that CI reads too: global.json, rust\rust-toolchain.toml,
# rust\lints\denice_rules\rust-toolchain.toml and eng\dev-tools.json.
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$RepoRoot = Split-Path -Parent $PSScriptRoot
$CargoHome = if ($env:CARGO_HOME) { $env:CARGO_HOME } else { Join-Path $env:USERPROFILE '.cargo' }
$ProductToolchain = Join-Path $RepoRoot 'rust/rust-toolchain.toml'
$RulesToolchain = Join-Path $RepoRoot 'rust/lints/denice_rules/rust-toolchain.toml'
$DevTools = Get-Content -Raw (Join-Path $RepoRoot 'eng/dev-tools.json') | ConvertFrom-Json
$DotnetPin = (Get-Content -Raw (Join-Path $RepoRoot 'global.json') | ConvertFrom-Json).sdk.version
$Usage = 'usage: eng\devsetup.ps1 [check | install [dotnet|rust|rust-checks ...] | install probe | run [args ...]]'

$Arch = switch ([System.Runtime.InteropServices.RuntimeInformation]::OSArchitecture) {
    'X64' { 'x64' }
    'Arm64' { 'arm64' }
    default { throw "devsetup.ps1: unsupported processor $_" }
}
$Rid = "win-$Arch"
$Triple = if ($Arch -eq 'arm64') { 'aarch64-pc-windows-msvc' } else { 'x86_64-pc-windows-msvc' }

# ---- The pin files ----------------------------------------------------------------------------------------------------

function Get-Pin([string]$Name) {
    $property = $DevTools.PSObject.Properties[$Name]
    $value = if ($property) { $property.Value } else { $null }
    if (-not $value) { throw "devsetup.ps1: eng/dev-tools.json has no `"$Name`"" }
    $value
}

# A string value, or each string of an array (which may span lines), of a rust-toolchain.toml.
function Get-TomlValue([string]$File, [string]$Key) {
    $text = Get-Content -Raw $File
    if ($text -match "(?m)^$Key\s*=\s*`"([^`"]*)`"") { return $Matches[1] }
    if ($text -match "(?ms)^$Key\s*=\s*\[(.*?)\]") { return @([regex]::Matches($Matches[1], '"([^"]*)"') | ForEach-Object { $_.Groups[1].Value }) }
    @()
}

# ---- Finding tools in their default places ----------------------------------------------------------------------------

$script:Found = @{ dotnet = $null; cargo = $null }
$script:DotnetVersion = $null
$script:Detail = ''

# A program in a folder under any of the PATHEXT extensions (.exe, .cmd, ...); null when there is none.
function Find-Program([string]$Directory, [string]$Name) {
    if (-not $Directory) { return $null }
    foreach ($extension in ($env:PATHEXT -split ';')) {
        $path = Join-Path $Directory "$Name$extension"
        if (Test-Path -LiteralPath $path -PathType Leaf) { return $path }
    }
    $null
}

function Get-DirectoryOnPath([string]$Name) {
    $command = Get-Command $Name -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($command) { Split-Path -Parent $command.Source } else { $null }
}

# The first .NET whose SDK resolves global.json (dotnet itself applies the pin): PATH first, then the default folders of
# Microsoft's installers (the install script's %LOCALAPPDATA%\Microsoft\dotnet, the Windows installer's
# %ProgramFiles%\dotnet).
function Find-Dotnet {
    foreach ($dir in @((Get-DirectoryOnPath 'dotnet'), (Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet'), (Join-Path $env:ProgramFiles 'dotnet'))) {
        $program = Find-Program $dir 'dotnet'
        if (-not $program) { continue }
        Push-Location $RepoRoot
        try { $version = & $program --version 2>$null } finally { Pop-Location }
        if ($LASTEXITCODE -eq 0 -and $version) {
            $script:Found.dotnet = $dir
            $script:DotnetVersion = "$version".Trim()
            return $true
        }
    }
    $script:Found.dotnet = $null
    $false
}

# rustup on PATH, else in rustup's default folder.
function Find-Rustup {
    foreach ($dir in @((Get-DirectoryOnPath 'rustup'), (Join-Path $CargoHome 'bin'))) {
        if (Find-Program $dir 'rustup') { $script:Found.cargo = $dir; return $true }
    }
    $script:Found.cargo = $null
    $false
}

# What was found goes on PATH for this script's child processes (rustup's proxies, the build).
function Use-FoundTools {
    foreach ($dir in @($script:Found.cargo, $script:Found.dotnet)) {
        if ($dir -and -not (($env:PATH -split ';') -contains $dir)) { $env:PATH = "$dir;$env:PATH" }
    }
}

function Test-Command([string]$Name) {
    $dir = Get-DirectoryOnPath $Name
    if ($dir) { $script:Detail = $dir; return $true }
    $script:Detail = 'not found'
    $false
}

# ---- The requirements -------------------------------------------------------------------------------------------------
# Id, label, install group (or admin) and the steps a gap blocks: build (dotnet build), app (the real app:
# eng\devsetup.ps1 run), rust (eng/rust-checks.sh).

$Requirements = @(
    @{ Id = 'dotnet'; Label = '.NET SDK'; Group = 'dotnet'; Steps = 'build app' }
    @{ Id = 'git-bash'; Label = 'Git for Windows'; Group = 'admin'; Steps = 'build app' }
    @{ Id = 'python'; Label = 'Python 3'; Group = 'admin'; Steps = 'build app' }
    @{ Id = 'msvc'; Label = 'MSVC C++ build tools'; Group = 'admin'; Steps = 'app rust' }
    @{ Id = 'rustup'; Label = 'rustup'; Group = 'rust'; Steps = 'app rust' }
    @{ Id = 'rust'; Label = 'Rust (product)'; Group = 'rust'; Steps = 'app rust' }
    @{ Id = 'rules'; Label = 'Rust (custom rules)'; Group = 'rust-checks'; Steps = 'rust' }
    @{ Id = 'cargo-llvm-cov'; Label = 'cargo-llvm-cov'; Group = 'rust-checks'; Steps = 'rust' }
    @{ Id = 'cargo-nextest'; Label = 'cargo-nextest'; Group = 'rust-checks'; Steps = 'rust' }
    @{ Id = 'cargo-dylint'; Label = 'cargo-dylint'; Group = 'rust-checks'; Steps = 'rust' }
    @{ Id = 'dylint-link'; Label = 'dylint-link'; Group = 'rust-checks'; Steps = 'rust' }
)

$StepNames = [ordered]@{
    build = 'build (dotnet build)'
    app = "real app (eng\devsetup.ps1 run: eng/build-install-layout.sh $Rid, the loader, the host)"
    rust = 'Rust checks (eng/rust-checks.sh)'
}

# The exact command for what devsetup does not install.
$AdminCommands = @{
    'git-bash' = 'winget install --id Git.Git -e'
    'python' = 'winget install --id Python.Python.3.13 -e'
    'msvc' = 'winget install --id Microsoft.VisualStudio.2022.BuildTools -e --override "--add Microsoft.VisualStudio.Workload.VCTools --includeRecommended --passive"'
}

# The Git Bash MSBuild runs eng/cefglue/build.sh under (eng/cefglue/cefglue.targets looks in the same two places).
function Get-GitBash {
    foreach ($root in @($env:ProgramW6432, $env:ProgramFiles)) {
        if (-not $root) { continue }
        $bash = Join-Path $root 'Git\bin\bash.exe'
        if (Test-Path -LiteralPath $bash -PathType Leaf) { return $bash }
    }
    $null
}

function Test-Dotnet {
    if (Find-Dotnet) { $script:Detail = "$script:DotnetVersion  $($script:Found.dotnet)"; return $true }
    $script:Detail = "no .NET SDK $DotnetPin (global.json) on PATH or in its default folders"
    $false
}

function Test-GitBash {
    $bash = Get-GitBash
    if ($bash) { $script:Detail = $bash; return $true }
    $script:Detail = 'no Git\bin\bash.exe under Program Files'
    $false
}

# python3, or python, that really runs (the Store's python.exe placeholder does not).
function Test-Python {
    foreach ($name in @('python3', 'python')) {
        $dir = Get-DirectoryOnPath $name
        if (-not $dir) { continue }
        & (Find-Program $dir $name) --version 2>$null | Out-Null
        if ($LASTEXITCODE -eq 0) { $script:Detail = $dir; return $true }
    }
    $script:Detail = 'not found'
    $false
}

# The Visual Studio C++ tools for this machine's processor, found by Visual Studio's own vswhere.
function Test-Msvc {
    $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
    $component = if ($Arch -eq 'arm64') { 'Microsoft.VisualStudio.Component.VC.Tools.ARM64' } else { 'Microsoft.VisualStudio.Component.VC.Tools.x86.x64' }
    if (Test-Path -LiteralPath $vswhere -PathType Leaf) {
        $path = & $vswhere -latest -products * -requires $component -property installationPath
        if ($path) { $script:Detail = "$path"; return $true }
    }
    $script:Detail = "no Visual Studio with $component"
    $false
}

function Test-Rustup {
    if (Find-Rustup) {
        $script:Detail = $script:Found.cargo
        if (-not (Get-DirectoryOnPath 'rustup')) { $script:Detail += ' (not on your PATH; devsetup uses it directly)' }
        return $true
    }
    $script:Detail = "not on PATH or in $CargoHome\bin"
    $false
}

# A pinned toolchain with every component and target its rust-toolchain.toml names.
function Test-Toolchain([string]$File) {
    $channel = Get-TomlValue $File 'channel'
    if (-not (Find-Rustup)) { $script:Detail = 'needs rustup'; return $false }
    $rustup = Find-Program $script:Found.cargo 'rustup'
    if (-not (& $rustup toolchain list | Where-Object { $_ -like "$channel-*" })) { $script:Detail = "$channel not installed"; return $false }
    $components = @(& $rustup component list --installed --toolchain $channel)
    $targets = @(& $rustup target list --installed --toolchain $channel)
    $missing = @()
    foreach ($component in @(Get-TomlValue $File 'components')) {
        $base = $component -replace '-preview$', ''   # rustup lists llvm-tools-preview under its current name, llvm-tools
        if (-not ($components | Where-Object { $_ -match "^$([regex]::Escape($base))(-preview)?-" })) { $missing += $component }
    }
    foreach ($target in @(Get-TomlValue $File 'targets')) {
        if ($targets -notcontains $target) { $missing += $target }
    }
    if ($missing) { $script:Detail = "$channel lacks: $($missing -join ' ')"; return $false }
    $script:Detail = "$channel  ($(@(Get-TomlValue $File 'components').Count) components, $(@(Get-TomlValue $File 'targets').Count) targets)"
    $true
}

# A cargo tool at its eng/dev-tools.json version, as eng/install-cargo-tool.sh records it (or cargo install, for one a
# developer built before).
function Test-CargoTool([string]$Name) {
    $want = Get-Pin $Name
    $record = Join-Path $CargoHome '.denice-cargo-tools'
    $crates = Join-Path $CargoHome '.crates.toml'
    $found = $null
    if (Test-Path -LiteralPath $record) {
        $line = Get-Content $record | Where-Object { $_ -match "^$([regex]::Escape($Name)) ([^ ]+)$" } | Select-Object -First 1
        if ($line -and $line -match "^$([regex]::Escape($Name)) ([^ ]+)$") { $found = $Matches[1] }
    }
    if (-not $found -and (Test-Path -LiteralPath $crates)) {
        $line = Get-Content $crates | Where-Object { $_ -match "^`"$([regex]::Escape($Name)) ([^ ]+) " } | Select-Object -First 1
        if ($line -and $line -match "^`"$([regex]::Escape($Name)) ([^ ]+) ") { $found = $Matches[1] }
    }
    if ($found -eq $want -and (Find-Program (Join-Path $CargoHome 'bin') $Name)) { $script:Detail = $want; return $true }
    $script:Detail = "$(if ($found) { $found } else { 'not installed' }), pinned $want (eng/dev-tools.json)"
    $false
}

function Test-Requirement([string]$Id) {
    switch ($Id) {
        'dotnet' { Test-Dotnet }
        'git-bash' { Test-GitBash }
        'python' { Test-Python }
        'msvc' { Test-Msvc }
        'rustup' { Test-Rustup }
        'rust' { Test-Toolchain $ProductToolchain }
        'rules' { Test-Toolchain $RulesToolchain }
        default { Test-CargoTool $Id }
    }
}

# ---- Installing (no administrator rights, default places only) --------------------------------------------------------

function Invoke-Checked([string]$Program, [string[]]$Arguments) {
    & $Program @Arguments
    if ($LASTEXITCODE -ne 0) { throw "devsetup.ps1: $Program $($Arguments -join ' ') exited $LASTEXITCODE" }
}

# Runs one of the repository's bash scripts under Git Bash, as on macOS and Linux; forward slashes, which Git Bash reads
# as Windows paths.
function Invoke-GitBashScript([string]$Script, [string[]]$Arguments) {
    $bash = Get-GitBash
    if (-not $bash) { throw "devsetup.ps1: $Script runs under Git Bash (Git for Windows); install it first" }
    Invoke-Checked $bash (@((Join-Path $RepoRoot $Script).Replace('\', '/')) + @($Arguments | ForEach-Object { $_.Replace('\', '/') }))
}

# A pinned installer of eng/dev-tools.json, through eng/download-pinned.sh (our copy first, SHA-256 checked).
function Get-PinnedTool([string]$File, [string]$Work) {
    $path = Join-Path $Work $File
    Invoke-GitBashScript 'eng/download-pinned.sh' @('--tool', $File, $path) | Out-Host   # the path is this function's only output
    $path
}

function Install-Requirement([string]$Id, [string]$Work) {
    switch ($Id) {
        'dotnet' {
            $installer = Get-PinnedTool 'dotnet-install.ps1' $Work
            & $installer -JsonFile (Join-Path $RepoRoot 'global.json')
        }
        'rustup' {
            $init = Get-PinnedTool "rustup-init-$Triple.exe" $Work
            Invoke-Checked $init @('-y', '--no-modify-path', '--default-toolchain', 'none')
        }
        { $_ -in 'rust', 'rules' } {
            $file = if ($Id -eq 'rust') { $ProductToolchain } else { $RulesToolchain }
            Find-Rustup | Out-Null
            Push-Location (Split-Path -Parent $file)
            try { Invoke-Checked (Find-Program $script:Found.cargo 'rustup') @('toolchain', 'install') } finally { Pop-Location }
        }
        default {
            # The same install as on macOS and Linux (eng/install-cargo-tool.sh: the pinned prebuilt program, SHA-256
            # checked).
            Invoke-GitBashScript 'eng/install-cargo-tool.sh' @($Id, $Triple, $CargoHome)
        }
    }
}

# ---- The report -------------------------------------------------------------------------------------------------------

# Checks every requirement whose group is in $Groups ('all' for every one) and prints one line each; for 'all', also
# which steps are ready. Returns the steps a gap blocks, one entry per gap.
function Show-Report([string[]]$Groups) {
    $blocked = @()
    $admin = @()
    Write-Output "Denice devsetup: Windows $([Environment]::OSVersion.Version), $Arch ($Rid)"
    Write-Output ''
    foreach ($requirement in $Requirements) {
        if ($Groups -notcontains 'all' -and $Groups -notcontains $requirement.Group) { continue }
        $status = 'ok'
        if (-not (Test-Requirement $requirement.Id)) {
            $status = 'MISSING'
            $blocked += $requirement.Steps
            if ($requirement.Group -eq 'admin') { $status = 'MISSING (admin)'; $admin += $AdminCommands[$requirement.Id] }
        }
        Write-Output ('  {0,-22} {1,-16} {2}' -f $requirement.Label, $status, $script:Detail)
        if ($status -ne 'ok') { Write-Output ('  {0,-22} {1,-16} blocks: {2}' -f '', '', $requirement.Steps) }
        Use-FoundTools
    }
    if ($Groups -contains 'all') {
        Write-Output ''
        $blockedSteps = @($blocked | ForEach-Object { $_ -split ' ' })
        foreach ($step in $StepNames.Keys) {
            $word = if ($blockedSteps -contains $step) { 'Blocked:' } else { 'Ready:  ' }
            Write-Output "$word $($StepNames[$step])"
        }
    }
    if ($admin) {
        Write-Output ''
        Write-Output 'These need an administrator or their own installer; devsetup does not install them. Run:'
        $admin | Sort-Object -Unique | ForEach-Object { Write-Output "  $_" }
    }
    $script:Blocked = @($blocked | ForEach-Object { $_ -split ' ' })
}

function Publish-PathToGitHub {
    if (-not $env:GITHUB_PATH) { return }
    foreach ($dir in @($script:Found.dotnet, $script:Found.cargo)) {
        if ($dir) { $dir | Out-File -FilePath $env:GITHUB_PATH -Append }
    }
}

# ---- Build slots ------------------------------------------------------------------------------------------------------

# The machine's number of build slots, max(1, physical cores / 4). Not in GitHub Actions: CI builds have no limit.
function Write-BuildSlots {
    if ($env:GITHUB_ACTIONS -eq 'true') { return }
    $cores = [int](Get-CimInstance Win32_Processor | Measure-Object -Property NumberOfCores -Sum).Sum
    $slots = [Math]::Max(1, [Math]::Floor($cores / 4))
    $dir = Join-Path $env:LOCALAPPDATA 'Denice\build-slots'
    New-Item -ItemType Directory -Force $dir | Out-Null
    Set-Content -Path (Join-Path $dir 'count') -Value $slots -Encoding ascii
    Write-Output ''
    Write-Output "Build slots: at most $slots .NET build(s) at once on this machine ($cores physical cores / 4, at least 1),"
    Write-Output "  in $(Join-Path $dir 'count'). A build that finds every slot in use waits and says"
    Write-Output "  'Waiting for a build slot ($slots in use)'; a slot frees when its build process exits, even a killed one."
    Write-Output '  An IDE that keeps its build process alive (Visual Studio, Rider, VS Code''s C# Dev Kit) holds a slot for as long'
    Write-Output '  as that process lives: close the IDE (or its build server) when command-line builds wait on it.'
}

# ---- Modes ------------------------------------------------------------------------------------------------------------

$script:Blocked = @()
$mode = if ($args.Count -gt 0) { $args[0] } else { 'check' }
$rest = @($args | Select-Object -Skip 1)
switch ($mode) {
    'check' {
        if ($rest.Count -gt 0) { throw $Usage }
        Show-Report @('all')
        if ($script:Blocked.Count -gt 0) {
            Write-Output ''
            Write-Output 'Not ready. eng\devsetup.ps1 install adds what it can, into your user folders (no administrator rights, no PATH or profile changes).'
            exit 1
        }
        exit 0
    }
    'install' {
        if ($rest.Count -eq 1 -and $rest[0] -eq 'probe') {
            $python = Get-Command python -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
            if (-not $python) { $python = Get-Command python3 -CommandType Application | Select-Object -First 1 }
            Invoke-Checked $python.Source @('-IB', (Join-Path $RepoRoot '.github/actions/ci-proof-plan/yaml_tool.py'))
            exit 0
        }
        $groups = if ($rest.Count -gt 0) { $rest } else { @('all') }
        foreach ($group in $groups) { if ($group -notin 'all', 'dotnet', 'rust', 'rust-checks') { throw $Usage } }
        $work = Join-Path ([IO.Path]::GetTempPath()) ('denice-devsetup-' + [Guid]::NewGuid())
        New-Item -ItemType Directory $work | Out-Null
        try {
            foreach ($requirement in $Requirements) {
                if ($requirement.Group -eq 'admin') { continue }
                if ($groups -notcontains 'all' -and $groups -notcontains $requirement.Group) { continue }
                if (Test-Requirement $requirement.Id) {
                    Write-Output "devsetup: $($requirement.Label) already installed, skipped"
                } else {
                    Write-Output "devsetup: installing $($requirement.Label)"
                    Install-Requirement $requirement.Id $work
                }
                Use-FoundTools
            }
        } finally {
            Remove-Item -Recurse -Force $work
        }
        Write-Output ''
        Show-Report $groups
        Publish-PathToGitHub
        Write-BuildSlots
        if ($script:Blocked.Count -gt 0) { exit 1 }
        exit 0
    }
    'run' {
        $report = Show-Report @('all')
        if ($script:Blocked -contains 'app') {
            $report | Write-Output
            Write-Output 'Not ready to run. eng\devsetup.ps1 install adds what it can.'
            exit 1
        }
        # The real app, unsigned: both halves with one version stamp (channel local), versions beside the app.
        $out = Join-Path $RepoRoot ".private/local/$Rid"
        Push-Location $RepoRoot
        try { Invoke-Checked (Get-GitBash) @('eng/build-install-layout.sh', $Rid, ".private/local/$Rid", 'local') } finally { Pop-Location }
        # The loader starts the newest version's host, which loads Denice Runtime into its own address space.
        & (Join-Path $out 'denice.exe') @rest
        exit $LASTEXITCODE
    }
    default { throw $Usage }
}
