$ErrorActionPreference = 'Stop'
$python = Get-Command python -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
if (-not $python) { $python = Get-Command python3 -CommandType Application | Select-Object -First 1 }
& $python.Source -IB (Join-Path $PSScriptRoot 'ci-rerun.py') @args
exit $LASTEXITCODE
