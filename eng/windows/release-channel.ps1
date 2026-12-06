# Copyright (c) Denice.ai. All rights reserved.
#
# Dot-sourced by eng/windows/test-release-install.ps1. The PowerShell twin of eng/install/release-channel.sh (see it for
# Tim's channel rule); eng/install/test-release-channel.sh holds both to one table.

# The updates.channel setting of the users a release is for: internal for fast (0.1.N-internal), pre-release for dev
# (0.1.N-pre-release), '' for main (0.1.N): the default, stable once a stable release exists. Any other tag throws.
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
