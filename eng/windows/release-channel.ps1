# Copyright (c) Denice.ai. All rights reserved.
#
# Dot-sourced by eng/windows/test-release-install.ps1. The PowerShell twin of eng/install/release-channel.sh (see it for
# Tim's channel rule); eng/install/test-release-channel.sh holds both to one table.

# The updates.channel setting of the users a release is for: internal for fast (0.1.N-internal), pre-release for dev
# (0.1.N-pre-release), '' for main (0.1.N): the default, stable. Any other tag throws.
function Get-DeniceUpdateChannel([string]$Tag) {
    if ($Tag -like '*-internal') { return 'internal' }
    if ($Tag -like '*-pre-release') { return 'pre-release' }
    if ($Tag -like '*-*') { throw "release-channel: $Tag is on no release channel" }
    return ''
}

# Whether a user who gets release B can have release A installed before it: for main, an earlier main; for dev, an
# earlier dev or main; for fast, an earlier fast (a Denice that knows the internal channel).
function Test-DeniceCanUpdateFrom([string]$B, [string]$A) {
    if ($B -like '*-internal') { return $A -like '*-internal' }
    if ($B -like '*-pre-release') { return ($A -like '*-pre-release') -or ($A -notlike '*-*') }
    if ($B -like '*-*') { return $false }
    return $A -notlike '*-*'
}

# Runs the installed Denice with its background update check off and on the release's own channel ($Channel, when set),
# through the route the running version supports: a version with the update controls on its command line gets them
# there. An older published version refuses those options and the run ends with exit 1; its background check still
# starts and is cancelled as the command ends, and on that first run it is not yet switched off. It then gets the
# controls the way it reads them, saved through `denice settings set`, before the command runs again. Returns the command's output; the
# exit code is in $LASTEXITCODE. The twin of without_background_updates in eng/install/release-channel.sh.
function Invoke-DeniceWithoutBackgroundUpdates([string]$Exe, [string[]]$Arguments, [string]$Channel) {
    $controls = @('--updates.enabled', 'false')
    if ($Channel) { $controls += @('--updates.channel', $Channel) }
    $errors = [IO.Path]::GetTempFileName()
    try {
        $out = & $Exe @Arguments @controls 2> $errors
        if ($LASTEXITCODE -eq 0 -or -not ((Get-Content -Raw $errors) -like '*--updates.enabled*')) {
            Get-Content $errors | ForEach-Object { [Console]::Error.WriteLine($_) }
            return $out
        }
    } finally {
        Remove-Item -Force $errors -ErrorAction SilentlyContinue
    }
    & $Exe settings set updates.enabled false | Out-Null   # only `denice update` reaches the network
    if ($LASTEXITCODE -ne 0) { throw 'denice settings set updates.enabled false failed' }
    if ($Channel) {
        & $Exe settings set updates.channel $Channel | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "denice settings set updates.channel $Channel failed" }
    }
    return & $Exe @Arguments
}
