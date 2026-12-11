[CmdletBinding()]
param()

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$tempDirectory = Join-Path ([IO.Path]::GetTempPath()) ('nf-pe-verifier-' + [Guid]::NewGuid().ToString('N'))
$null = New-Item -ItemType Directory -Path $tempDirectory

function Set-UInt32([byte[]]$bytes, [int]$offset, [uint32]$value) {
    [Array]::Copy([BitConverter]::GetBytes($value), 0, $bytes, $offset, 4)
}

function Test-Fixture([string]$name, [byte[]]$data, [byte]$nextFlags, [byte]$sentinelFlags, [bool]$shouldPass) {
    $dataStart = 152
    $filesStart = $dataStart + $data.Length
    $filesEnd = $filesStart + 24
    $pe = [byte[]]::new($filesEnd)
    [Array]::Copy([Text.Encoding]::ASCII.GetBytes('NFMRK2'), 0, $pe, 0, 6)
    Set-UInt32 $pe 80 128
    Set-UInt32 $pe 84 $dataStart
    Set-UInt32 $pe 88 $filesStart
    Set-UInt32 $pe 100 $filesStart
    Set-UInt32 $pe 104 $filesEnd
    $pe[128] = 1
    $pe[130] = 4
    $pe[136] = 2
    $pe[138] = 1
    $pe[139] = $nextFlags
    Set-UInt32 $pe 140 4
    $pe[144] = 0xFF
    $pe[145] = 0x7F
    $pe[147] = $sentinelFlags
    Set-UInt32 $pe 148 $data.Length
    [Array]::Copy($data, 0, $pe, $dataStart, $data.Length)
    Set-UInt32 $pe ($filesStart + 12) 2

    $resource = [byte[]]::new(40)
    Set-UInt32 $resource 0 ([uint32]::Parse('F995B0A8', [Globalization.NumberStyles]::HexNumber))
    Set-UInt32 $resource 4 2
    Set-UInt32 $resource 8 20
    Set-UInt32 $resource 12 8
    Set-UInt32 $resource 16 2
    $resource[20] = 1
    $resource[22] = 4
    Set-UInt32 $resource 24 2
    $resource[28] = 2
    $resource[30] = 1
    Set-UInt32 $resource 32 2
    [Array]::Copy([byte[]](1, 2, 3, 4), 0, $resource, 36, 4)

    $pePath = Join-Path $tempDirectory "$name.pe"
    $resourcePath = Join-Path $tempDirectory "$name.nanoresources"
    [IO.File]::WriteAllBytes($pePath, $pe)
    [IO.File]::WriteAllBytes($resourcePath, $resource)
    $failed = $false
    try {
        & (Join-Path $PSScriptRoot 'Verify-PeResources.ps1') -PePath $pePath -ResourcePath $resourcePath
    }
    catch {
        if ($_.Exception.Message -notmatch 'PE resource .* has length') {
            throw
        }
        $failed = $true
    }
    if ($failed -eq $shouldPass) {
        throw "Unexpected verifier result for $name."
    }
}

try {
    Test-Fixture 'aligned' ([byte[]](1, 2, 0, 0, 3, 4)) 2 0 $true
    Test-Fixture 'flags-mask' ([byte[]](1, 2, 0, 0, 3, 4)) 0x82 0 $true
    Test-Fixture 'extra-before-padding' ([byte[]](1, 2, 0xFF, 0, 3, 4)) 1 0 $false
    Test-Fixture 'sentinel-padding' ([byte[]](1, 2, 0, 0, 3, 4, 0)) 2 1 $true
    Test-Fixture 'extra-before-sentinel-padding' ([byte[]](1, 2, 0, 0, 3, 4, 0xFF, 0)) 2 1 $false
    Write-Host 'PE resource boundary checks passed.'
}
finally {
    Remove-Item -LiteralPath $tempDirectory -Recurse -Force
}
