[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$PePath,
    [Parameter(Mandatory = $true)]
    [string[]]$ResourcePaths
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if ($ResourcePaths.Count -ne 2) {
    throw 'This check requires the two smoke resource files.'
}
$verifier = Join-Path $PSScriptRoot 'Verify-SmokePeResources.ps1'
$temp = Join-Path ([IO.Path]::GetTempPath()) ('nf-pe-check-' + [Guid]::NewGuid().ToString('N'))

function Assert-Rejected([string]$name, [string]$pe, [string[]]$resources) {
    $rejected = $false
    try {
        & $verifier -PePath $pe -ResourcePaths $resources
    }
    catch {
        $rejected = $true
    }
    if (-not $rejected) {
        throw "Verifier accepted $name."
    }
}

try {
    $null = New-Item -ItemType Directory -Path $temp
    & $verifier -PePath $PePath -ResourcePaths $ResourcePaths
    Assert-Rejected 'a missing resource file' $PePath @($ResourcePaths[0])

    $corruptResource = Join-Path $temp ([IO.Path]::GetFileName($ResourcePaths[0]))
    $bytes = [IO.File]::ReadAllBytes((Resolve-Path -LiteralPath $ResourcePaths[0]).Path)
    $bytes[$bytes.Length - 1] = $bytes[$bytes.Length - 1] -bxor 1
    [IO.File]::WriteAllBytes($corruptResource, $bytes)
    Assert-Rejected 'a changed resource payload' $PePath @($corruptResource, $ResourcePaths[1])

    $corruptPe = Join-Path $temp 'overlapping.pe'
    $bytes = [IO.File]::ReadAllBytes((Resolve-Path -LiteralPath $PePath).Path)
    $filesStart = [BitConverter]::ToUInt32($bytes, 100)
    [Array]::Copy($bytes, $filesStart + 20, $bytes, $filesStart + 44, 4)
    [IO.File]::WriteAllBytes($corruptPe, $bytes)
    Assert-Rejected 'overlapping resource file ranges' $corruptPe $ResourcePaths
    Write-Host 'Multi-file PE verifier checks passed.'
}
finally {
    if (Test-Path -LiteralPath $temp) {
        Remove-Item -LiteralPath $temp -Recurse -Force
    }
}
