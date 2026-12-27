# Copyright (c) Denice.ai. All rights reserved.
#
# Tests eng/devsetup.ps1 on Windows, without the network and without touching the real user folders: a scratch copy of
# the repository's pin files, scratch user and program folders, and stand-ins (PowerShell scripts) for every tool.
#   1. check finds .NET and rustup where their installers put them by default, even off PATH, reads the pins from
#      global.json, both rust-toolchain.toml files and eng/dev-tools.json, and names each gap and the steps it blocks.
#   2. Git for Windows, Python and the C++ build tools are checked only, with the exact winget command printed.
#   3. install adds only what is missing: .NET through the pinned dotnet-install.ps1 (our copy, through
#      eng/download-pinned.sh under Git Bash) with only -JsonFile (its default folder), the
#      toolchains, and the cargo tools as their prebuilt programs (eng/install-cargo-tool.sh under this machine's Git
#      Bash, from a scratch copy of our mirror), each checked against its pin; a second install skips everything; in
#      GitHub Actions it publishes PATH.
#   4. install writes the machine's build slots, max(1, physical cores / 4), to the per-user build-slots count file,
#      and names the IDE caveat; in GitHub Actions it writes none (CI builds have no limit).
#   5. run is refused while the real app cannot be built.
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$repo = Split-Path -Parent $PSScriptRoot
$work = Join-Path ([IO.Path]::GetTempPath()) ('denice-devsetup-test-' + [Guid]::NewGuid())
$saved = @{}
foreach ($name in 'PATH', 'PATHEXT', 'USERPROFILE', 'LOCALAPPDATA', 'ProgramFiles', 'ProgramW6432', 'ProgramFiles(x86)', 'CARGO_HOME', 'RUSTUP_HOME', 'GITHUB_PATH', 'GITHUB_ACTIONS', 'DEVSETUP_TEST_CALLS', 'DENICE_DOWNLOAD_MIRROR', 'DENICE_DOWNLOAD_PAUSE') {
    $saved[$name] = [Environment]::GetEnvironmentVariable($name)
}
function Fail([string]$Message) { throw "test-devsetup.ps1: FAIL $Message" }
function Ok([string]$Message) { Write-Output "test-devsetup.ps1: ok  $Message" }
function Line([string]$Label, [string]$Output) {
    $line = ($Output -split "`r?`n") | Where-Object { $_ -like "  $Label *" } | Select-Object -First 1
    if (-not $line) { Fail "no line for $Label in: $Output" }
    $line
}

try {
    # The scratch repository: devsetup and the real pin files.
    $fixture = Join-Path $work 'repo'
    New-Item -ItemType Directory (Join-Path $fixture 'eng'), (Join-Path $fixture 'rust/lints/denice_rules') | Out-Null
    Copy-Item (Join-Path $repo 'eng/devsetup.ps1'), (Join-Path $repo 'eng/dev-tools.json'), (Join-Path $repo 'eng/install-cargo-tool.sh'), (Join-Path $repo 'eng/download-pinned.sh') (Join-Path $fixture 'eng')
    Copy-Item (Join-Path $repo 'global.json') $fixture
    Copy-Item (Join-Path $repo 'rust/rust-toolchain.toml') (Join-Path $fixture 'rust')
    Copy-Item (Join-Path $repo 'rust/lints/denice_rules/rust-toolchain.toml') (Join-Path $fixture 'rust/lints/denice_rules')
    $devsetup = Join-Path $fixture 'eng/devsetup.ps1'
    $pins = Get-Content -Raw (Join-Path $repo 'eng/dev-tools.json') | ConvertFrom-Json
    $dotnetPin = (Get-Content -Raw (Join-Path $repo 'global.json') | ConvertFrom-Json).sdk.version
    $productChannel = if ((Get-Content -Raw (Join-Path $repo 'rust/rust-toolchain.toml')) -match '(?m)^channel\s*=\s*"([^"]*)"') { $Matches[1] }
    $rulesChannel = if ((Get-Content -Raw (Join-Path $repo 'rust/lints/denice_rules/rust-toolchain.toml')) -match '(?m)^channel\s*=\s*"([^"]*)"') { $Matches[1] }
    $tools = 'cargo-llvm-cov', 'cargo-nextest', 'cargo-dylint', 'dylint-link'
    $triple = if ([System.Runtime.InteropServices.RuntimeInformation]::OSArchitecture -eq 'Arm64') { 'aarch64-pc-windows-msvc' } else { 'x86_64-pc-windows-msvc' }
    # This machine's Git for Windows, which the cargo tools install under.
    $realGit = @($saved['ProgramW6432'], $saved['ProgramFiles']) | Where-Object { $_ -and (Test-Path -LiteralPath (Join-Path $_ 'Git\bin\bash.exe')) } | Select-Object -First 1
    if (-not $realGit) { Fail 'no Git for Windows on this machine to install the cargo tools under' }
    $realGit = Join-Path $realGit 'Git'
    # The scratch mirror: per tool, a stand-in program in an archive laid out as its project's, named as our copy, with
    # the fixture's pin for this machine set to its SHA-256.
    $mirror = New-Item -ItemType Directory (Join-Path $work 'mirror')
    $fixturePins = Join-Path $fixture 'eng/dev-tools.json'
    $pinText = Get-Content -Raw $fixturePins
    foreach ($tool in $tools) {
        $source = New-Item -ItemType Directory (Join-Path $work "tool-src/$tool-$triple")
        Set-Content (Join-Path $source "$tool.exe") "stand-in $tool"
        $copy = "$tool-$($pins.$tool)-$triple.tar.gz"
        & (Join-Path $realGit 'bin\bash.exe') -c "cd '$((Join-Path $work 'tool-src').Replace('\', '/'))' && tar -czf '../mirror/$copy' '$tool-$triple'"
        if ($LASTEXITCODE -ne 0) { Fail "could not make the stand-in archive $copy" }
        $sum = (Get-FileHash -Algorithm SHA256 (Join-Path $mirror $copy)).Hash.ToLowerInvariant()
        $key = "$tool-$triple-sha256"
        if ($pinText -match "`"$([regex]::Escape($key))`"") {
            $pinText = $pinText -replace "`"$([regex]::Escape($key))`": `"[^`"]*`"", "`"$key`": `"$sum`""
        } else {
            $pinText = $pinText -replace "(?m)^(  `"$([regex]::Escape($tool))`": `"[^`"]*`",)", "`$1`n  `"$key`": `"$sum`","
        }
    }
    # The stand-in dotnet-install.ps1 as our copy (named as eng/download-pinned.sh --tool-plan names it), with the
    # fixture's pin set to its SHA-256. It runs inside devsetup.ps1, so the paths it needs are written into it.
    $dotnetTemplateForTest = Join-Path $work 'dotnet-template\dotnet.ps1'
    $plan = & (Join-Path $realGit 'bin\bash.exe') (Join-Path $repo 'eng/download-pinned.sh').Replace('\', '/') --tool-plan
    if ($LASTEXITCODE -ne 0) { Fail 'eng/download-pinned.sh --tool-plan failed' }
    $installerCopy = ($plan | Where-Object { $_ -like '* https://*/dotnet-install.ps1' } | Select-Object -First 1) -split ' ' | Select-Object -First 1
    if (-not $installerCopy) { Fail "no dotnet-install.ps1 in the pinned tool files: $plan" }
    Set-Content -LiteralPath (Join-Path $mirror $installerCopy) @"
Add-Content (Join-Path `$env:DEVSETUP_TEST_CALLS 'installers') "dotnet-install.ps1 `$(`$args -join ' ')"
Copy-Item '$dotnetTemplateForTest' (New-Item -ItemType Directory -Force (Join-Path `$env:LOCALAPPDATA 'Microsoft\dotnet'))
New-Item -ItemType Directory -Force (Join-Path `$env:LOCALAPPDATA 'Microsoft\dotnet\sdk\$dotnetPin') | Out-Null
"@
    $sum = (Get-FileHash -Algorithm SHA256 (Join-Path $mirror $installerCopy)).Hash.ToLowerInvariant()
    $pinText = $pinText -replace '"dotnet-install\.ps1-sha256": "[^"]*"', "`"dotnet-install.ps1-sha256`": `"$sum`""
    Set-Content -LiteralPath $fixturePins -Value $pinText -NoNewline
    $env:DENICE_DOWNLOAD_PAUSE = '0'

    # Stand-in programs are PowerShell scripts, found through PATHEXT like any program.
    function Write-Stub([string]$Path, [string]$Body) {
        New-Item -ItemType Directory -Force (Split-Path -Parent $Path) | Out-Null
        Set-Content -LiteralPath $Path -Value $Body
    }
    # A .NET whose SDK folder decides whether it resolves global.json.
    function New-Dotnet([string]$Directory, [string]$Sdk) {
        Write-Stub (Join-Path $Directory 'dotnet.ps1') @'
if ($args[0] -ne '--version') { exit 3 }
$pin = (Get-Content -Raw 'global.json' | ConvertFrom-Json).sdk.version
if (Test-Path (Join-Path $PSScriptRoot "sdk/$pin")) { Write-Output $pin; exit 0 }
exit 145
'@
        New-Item -ItemType Directory -Force (Join-Path $Directory "sdk/$Sdk") | Out-Null
    }
    # rustup and cargo as rustup-init installs them; toolchains live in ~/.rustup/state/<channel>.
    function New-Rust {
        $bin = Join-Path $env:USERPROFILE '.cargo/bin'
        Write-Stub (Join-Path $bin 'rustup.ps1') @'
$state = Join-Path $env:USERPROFILE '.rustup/state'
$arguments = $args
switch ("$($arguments[0]) $($arguments[1])") {
    'toolchain list' { if (Test-Path $state) { Get-ChildItem $state | ForEach-Object { "$($_.Name)-test-triple" } } }
    'component list' { Get-Content (Join-Path $state "$($arguments[4])/components") }
    'target list' { Get-Content (Join-Path $state "$($arguments[4])/targets") }
    'toolchain install' {
        $toml = Get-Content -Raw 'rust-toolchain.toml'
        $channel = if ($toml -match '(?m)^channel\s*=\s*"([^"]*)"') { $Matches[1] }
        Add-Content (Join-Path $env:DEVSETUP_TEST_CALLS 'rustup') "toolchain install $channel in $((Get-Location).Path)"
        $dir = New-Item -ItemType Directory -Force (Join-Path $state $channel)
        $components = if ($toml -match '(?m)^components\s*=\s*\[([^\]]*)\]') { [regex]::Matches($Matches[1], '"([^"]*)"') | ForEach-Object { ($_.Groups[1].Value -replace '-preview$', '') + '-test-triple' } } else { @() }
        $targets = if ($toml -match '(?ms)^targets\s*=\s*\[(.*?)\]') { [regex]::Matches($Matches[1], '"([^"]*)"') | ForEach-Object { $_.Groups[1].Value } } else { @() }
        Set-Content (Join-Path $dir 'components') @($components)
        Set-Content (Join-Path $dir 'targets') @($targets)
    }
    default { exit 3 }
}
exit 0
'@
        Write-Stub (Join-Path $bin 'cargo.ps1') @'
Add-Content (Join-Path $env:DEVSETUP_TEST_CALLS 'cargo') "cargo $($args -join ' ')"
exit 3
'@
    }
    # The link to this machine's Git is removed as a link (never recursed into) before any scratch folder is deleted.
    function Remove-GitLink {
        $link = Join-Path $work 'machine\programs\Git'
        if ((Test-Path -LiteralPath $link) -and (Get-Item -LiteralPath $link -Force).LinkType) {
            cmd /c rmdir "$link"
            if ($LASTEXITCODE -ne 0) { throw "could not remove the link $link" }
        }
    }
    # A clean machine for each test: empty user and program folders, only Windows itself on PATH.
    function Reset-Machine {
        Remove-GitLink
        if (Test-Path (Join-Path $work 'machine')) { Remove-Item -Recurse -Force (Join-Path $work 'machine') }
        $machine = New-Item -ItemType Directory (Join-Path $work 'machine')
        foreach ($dir in 'user', 'local', 'programs', 'programs86', 'calls') { New-Item -ItemType Directory (Join-Path $machine $dir) | Out-Null }
        $env:USERPROFILE = Join-Path $machine 'user'
        $env:LOCALAPPDATA = Join-Path $machine 'local'
        $env:ProgramFiles = Join-Path $machine 'programs'
        $env:ProgramW6432 = Join-Path $machine 'programs'
        ${env:ProgramFiles(x86)} = Join-Path $machine 'programs86'
        $env:DEVSETUP_TEST_CALLS = Join-Path $machine 'calls'
        $env:PATH = "$env:SystemRoot\System32;$PSHOME"
        $env:PATHEXT = '.PS1;.COM;.EXE;.BAT;.CMD'
        Remove-Item Env:CARGO_HOME, Env:RUSTUP_HOME, Env:GITHUB_PATH, Env:GITHUB_ACTIONS -ErrorAction SilentlyContinue
    }
    function Invoke-Devsetup {
        $output = & $devsetup @args *>&1 | Out-String
        [pscustomobject]@{ Output = $output; Code = $LASTEXITCODE }
    }
    function Install-Everything {
        New-Dotnet (Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet') $dotnetPin
        New-Item -ItemType Directory -Force (Join-Path $env:ProgramFiles 'Git\bin') | Out-Null
        Set-Content (Join-Path $env:ProgramFiles 'Git\bin\bash.exe') ''
        New-Rust
        $bin = Join-Path $env:USERPROFILE '.cargo/bin'
        Push-Location (Join-Path $fixture 'rust'); & (Join-Path $bin 'rustup.ps1') toolchain install; Pop-Location
        Push-Location (Join-Path $fixture 'rust/lints/denice_rules'); & (Join-Path $bin 'rustup.ps1') toolchain install; Pop-Location
        foreach ($tool in $tools) {
            Set-Content (Join-Path $bin "$tool.ps1") 'exit 0'
            Add-Content (Join-Path $env:USERPROFILE '.cargo/.denice-cargo-tools') "$tool $($pins.$tool)"
        }
        Get-ChildItem $env:DEVSETUP_TEST_CALLS | Remove-Item
    }

    # 1. A machine with nothing.
    Reset-Machine
    $result = Invoke-Devsetup check
    if ($result.Code -eq 0) { Fail "check passed on an empty machine: $($result.Output)" }
    if ((Line '.NET SDK' $result.Output) -notmatch "MISSING .*no \.NET SDK $([regex]::Escape($dotnetPin)) \(global\.json\)") { Fail ".NET is not reported missing: $($result.Output)" }
    if ((Line 'rustup' $result.Output) -notmatch 'MISSING') { Fail "rustup is not reported missing: $($result.Output)" }
    if ($result.Output -notmatch 'blocks: build app') { Fail "the .NET gap does not name its steps: $($result.Output)" }
    if ($result.Output -notmatch '(?m)^Blocked: build \(dotnet build\)') { Fail "the build is not reported blocked: $($result.Output)" }
    foreach ($command in 'winget install --id Git.Git -e', 'winget install --id Microsoft.VisualStudio.2022.BuildTools -e') {
        if (-not $result.Output.Contains("  $command")) { Fail "the command '$command' is not printed: $($result.Output)" }
    }
    Ok 'an empty machine: every tool missing, the steps each blocks, the winget commands printed, exit 1'

    # 2. Every tool where its installer puts it by default, none on PATH: found.
    Reset-Machine
    Install-Everything
    $result = Invoke-Devsetup check
    $local = [regex]::Escape((Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet'))
    if ((Line '.NET SDK' $result.Output) -notmatch "ok .*$([regex]::Escape($dotnetPin))  $local") { Fail ".NET in its default folder is not found: $($result.Output)" }
    if ((Line 'rustup' $result.Output) -notmatch 'ok .*\(not on your PATH; devsetup uses it directly\)') { Fail "rustup in ~\.cargo\bin is not found off PATH: $($result.Output)" }
    if ((Line 'Rust (product)' $result.Output) -notmatch "ok .*$([regex]::Escape($productChannel))  \(3 components, 6 targets\)") { Fail "the product toolchain is not read: $($result.Output)" }
    if ((Line 'Rust (custom rules)' $result.Output) -notmatch "ok .*$([regex]::Escape($rulesChannel))") { Fail "the rules toolchain is not found: $($result.Output)" }
    if ((Line 'cargo-llvm-cov' $result.Output) -notmatch "ok .*$([regex]::Escape($pins.'cargo-llvm-cov'))") { Fail "cargo-llvm-cov is not read from eng/dev-tools.json: $($result.Output)" }
    if ((Line 'Git for Windows' $result.Output) -notmatch 'ok') { Fail "Git Bash under Program Files is not found: $($result.Output)" }
    Ok 'every tool in its default place (none on PATH) is found; pins from global.json, rust-toolchain.toml, dev-tools.json'

    # 3. What is wrong is named: a missing target, a cargo tool at another version.
    $targets = Join-Path $env:USERPROFILE ".rustup/state/$productChannel/targets"
    Set-Content $targets @(Get-Content $targets | Where-Object { $_ -ne 'x86_64-pc-windows-msvc' })
    $record = Join-Path $env:USERPROFILE '.cargo/.denice-cargo-tools'
    Set-Content $record @(Get-Content $record | ForEach-Object { $_ -replace '^cargo-dylint [^ ]*', 'cargo-dylint 0.0.1' })
    $result = Invoke-Devsetup check
    if ($result.Code -eq 0) { Fail "check passed with a target missing: $($result.Output)" }
    if ((Line 'Rust (product)' $result.Output) -notmatch 'MISSING .*lacks: x86_64-pc-windows-msvc') { Fail "the missing target is not named: $($result.Output)" }
    if ((Line 'cargo-dylint' $result.Output) -notmatch "MISSING .*0\.0\.1, pinned $([regex]::Escape($pins.'cargo-dylint'))") { Fail "the wrong cargo-dylint is not named: $($result.Output)" }
    Ok 'a missing target and a cargo tool at another version are named'

    # 4. install: .NET through dotnet-install.ps1 into its default folder; the toolchains and cargo tools at their pins.
    Reset-Machine
    New-Rust
    # Git for Windows where its installer puts it (this machine's own, linked into the scratch Program Files), and our
    # mirror replaced by the scratch one.
    New-Item -ItemType Junction -Path (Join-Path $env:ProgramFiles 'Git') -Target $realGit | Out-Null
    $env:DENICE_DOWNLOAD_MIRROR = 'file:///' + $mirror.FullName.Replace('\', '/')
    New-Dotnet (Join-Path $work 'dotnet-template') $dotnetPin
    $result = Invoke-Devsetup install
    $installers = Get-Content (Join-Path $env:DEVSETUP_TEST_CALLS 'installers')
    if ($installers -ne "dotnet-install.ps1 -JsonFile $(Join-Path $fixture 'global.json')") { Fail "dotnet-install.ps1 is not run with only -JsonFile: $installers" }
    $rustup = @(Get-Content (Join-Path $env:DEVSETUP_TEST_CALLS 'rustup'))
    if (($rustup -join '|') -ne "toolchain install $productChannel in $(Join-Path $fixture 'rust')|toolchain install $rulesChannel in $(Join-Path $fixture 'rust/lints/denice_rules')") { Fail "the toolchains are installed as $rustup" }
    if (Test-Path (Join-Path $env:DEVSETUP_TEST_CALLS 'cargo')) { Fail "a cargo tool was compiled: $(Get-Content (Join-Path $env:DEVSETUP_TEST_CALLS 'cargo'))" }
    $recorded = @(Get-Content (Join-Path $env:USERPROFILE '.cargo/.denice-cargo-tools'))
    foreach ($tool in $tools) {
        $program = Join-Path $env:USERPROFILE ".cargo/bin/$tool.exe"
        if (-not (Test-Path -LiteralPath $program) -or (Get-Content -Raw $program).Trim() -ne "stand-in $tool") { Fail "$tool is not the program from its archive: $($result.Output)" }
        if ($recorded -notcontains "$tool $($pins.$tool)") { Fail "$tool $($pins.$tool) is not recorded: $recorded" }
    }
    if ((Line '.NET SDK' $result.Output) -notmatch 'ok') { Fail ".NET is not there after install: $($result.Output)" }
    Ok 'install adds .NET (dotnet-install.ps1 -JsonFile only), both toolchains and the cargo tools (prebuilt, our copy) at their pins'

    Get-ChildItem $env:DEVSETUP_TEST_CALLS | Remove-Item
    $env:GITHUB_PATH = Join-Path $work 'github-path'
    Set-Content $env:GITHUB_PATH ''
    $result = Invoke-Devsetup install rust
    if (Get-ChildItem $env:DEVSETUP_TEST_CALLS) { Fail "the second install ran something: $($result.Output)" }
    if ($result.Output -notmatch 'devsetup: rustup already installed, skipped') { Fail "the second install did not skip rustup: $($result.Output)" }
    if ((Get-Content $env:GITHUB_PATH) -notcontains (Join-Path $env:USERPROFILE '.cargo\bin')) { Fail "`$GITHUB_PATH does not get .cargo\bin: $(Get-Content $env:GITHUB_PATH)" }
    if ($result.Output -match '\.NET SDK') { Fail "install rust reported .NET: $($result.Output)" }
    Ok 'a second install skips everything; install rust handles only Rust and puts .cargo\bin on $GITHUB_PATH'

    # 4b. Build slots: install writes max(1, physical cores / 4) for every checkout of this machine; never in GitHub Actions.
    Remove-Item Env:GITHUB_PATH
    $slotsFile = Join-Path $env:LOCALAPPDATA 'Denice\build-slots\count'
    $cores = [int](Get-CimInstance Win32_Processor | Measure-Object -Property NumberOfCores -Sum).Sum
    $expected = [Math]::Max(1, [Math]::Floor($cores / 4))
    $result = Invoke-Devsetup install
    if (-not (Test-Path $slotsFile) -or (Get-Content $slotsFile).Trim() -ne "$expected") { Fail "$cores physical cores did not give $expected build slots in $slotsFile" }
    if ($result.Output -notmatch "Build slots: at most $expected \.NET build\(s\) at once") { Fail "install does not report the build slots: $($result.Output)" }
    if ($result.Output -notmatch 'An IDE that keeps its build process alive') { Fail "install does not name the IDE caveat: $($result.Output)" }
    Remove-Item $slotsFile
    $env:GITHUB_ACTIONS = 'true'
    $result = Invoke-Devsetup install
    Remove-Item Env:GITHUB_ACTIONS
    if (Test-Path $slotsFile) { Fail 'install wrote build slots in GitHub Actions' }
    if ($result.Output -match 'Build slots') { Fail "install reported build slots in GitHub Actions: $($result.Output)" }
    Ok 'install writes max(1, physical cores / 4) build slots to the per-user count file, with the IDE caveat; none in GitHub Actions'

    # 5. run is refused while the real app cannot be built.
    Reset-Machine
    $result = Invoke-Devsetup run gui
    if ($result.Code -eq 0 -or $result.Output -notmatch 'Not ready to run') { Fail "run went ahead on an empty machine: $($result.Output)" }
    Ok 'run is refused while the real app cannot be built'
    Write-Output 'test-devsetup.ps1: PASS'
} finally {
    $link = Join-Path $work 'machine\programs\Git'
    if ((Test-Path -LiteralPath $link) -and (Get-Item -LiteralPath $link -Force).LinkType) { cmd /c rmdir "$link" }
    foreach ($name in $saved.Keys) { [Environment]::SetEnvironmentVariable($name, $saved[$name]) }
    # Never recurse through a link to this machine's Git: the scratch folder is left behind if the link is still there.
    $linked = (Test-Path -LiteralPath $link) -and (Get-Item -LiteralPath $link -Force).LinkType
    if ((Test-Path $work) -and -not $linked) { Remove-Item -Recurse -Force $work }
}
# The last devsetup run above exited 1 on purpose; the test itself passed.
exit 0
