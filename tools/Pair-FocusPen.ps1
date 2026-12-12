$ErrorActionPreference = 'Stop'
$exe = Join-Path $PSScriptRoot 'FindFocusPen.exe'
if (!(Test-Path -LiteralPath $exe)) {
    $exe = Join-Path (Split-Path $PSScriptRoot) 'out\FindFocusPen.exe'
    $builder = Join-Path $PSScriptRoot 'Build-PenTools.ps1'
    if (Test-Path -LiteralPath $builder) {
        # Build from this checkout so an old binary cannot silently ignore --select.
        & $builder
    }
}
& $exe --select
exit $LASTEXITCODE
