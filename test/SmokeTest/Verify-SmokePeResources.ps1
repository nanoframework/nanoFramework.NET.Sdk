[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$PePath,
    [Parameter(Mandatory = $true)]
    [string[]]$ResourcePaths
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$pe = [IO.File]::ReadAllBytes((Resolve-Path -LiteralPath $PePath).Path)
if ($pe.Length -lt 128 -or [Text.Encoding]::ASCII.GetString($pe, 0, 6) -ne 'NFMRK2') {
    throw 'Expected a little-endian NFMRK2 assembly.'
}

function Get-TableStart([int]$index) {
    $offset = [BitConverter]::ToUInt32($pe, 36 + 4 * $index)
    if ($offset -gt $pe.Length) {
        throw "Invalid PE table offset for table $index."
    }
    return [int]$offset
}

$resourcesStart = Get-TableStart 11
$dataStart = Get-TableStart 12
$dataEnd = (Get-TableStart 13) - $pe[108 + 12]
$resourcesEnd = $dataStart - $pe[108 + 11]
$stringsStart = Get-TableStart 13
$stringsEnd = (Get-TableStart 14) - $pe[108 + 13]
$filesStart = Get-TableStart 16
$filesEnd = (Get-TableStart 17) - $pe[108 + 16]
if ($resourcesEnd -le $resourcesStart -or ($resourcesEnd - $resourcesStart) % 8 -ne 0 -or
    $dataEnd -lt $dataStart -or $stringsEnd -lt $stringsStart -or
    $filesEnd -lt $filesStart -or ($filesEnd - $filesStart) % 24 -ne 0) {
    throw 'Invalid PE resource table layout.'
}

$recordCount = ($resourcesEnd - $resourcesStart) / 8 - 1
$sentinel = $resourcesStart + 8 * $recordCount
if ([BitConverter]::ToUInt16($pe, $sentinel) -ne 0x7FFF -or $pe[$sentinel + 2] -ne 0 -or
    [BitConverter]::ToUInt32($pe, $sentinel + 4) -ne $dataEnd - $dataStart) {
    throw 'Invalid PE resource sentinel.'
}
if (($filesEnd - $filesStart) / 24 -ne $ResourcePaths.Count) {
    throw 'PE resource file count does not match the supplied files.'
}

$inputs = [Collections.Generic.Dictionary[string,string]]::new([StringComparer]::Ordinal)
foreach ($path in $ResourcePaths) {
    $name = [IO.Path]::GetFileName($path)
    if ($inputs.ContainsKey($name)) {
        throw "Duplicate resource input $name."
    }
    $inputs[$name] = (Resolve-Path -LiteralPath $path).Path
}

$seenRecords = @{}
for ($fileOffset = $filesStart; $fileOffset -lt $filesEnd; $fileOffset += 24) {
    $count = [BitConverter]::ToUInt32($pe, $fileOffset + 12)
    $nameOffset = $stringsStart + [BitConverter]::ToUInt16($pe, $fileOffset + 16)
    $startIndex = [BitConverter]::ToUInt32($pe, $fileOffset + 20)
    if ([BitConverter]::ToUInt32($pe, $fileOffset) -ne 2 -or
        [BitConverter]::ToUInt32($pe, $fileOffset + 4) -ne 4 -or
        [BitConverter]::ToUInt32($pe, $fileOffset + 8) -ne 8 -or
        $count -eq 0 -or $nameOffset -ge $stringsEnd -or [long]$startIndex + $count -gt $recordCount) {
        throw 'Invalid PE resource file record.'
    }
    $nameEnd = $nameOffset
    while ($nameEnd -lt $stringsEnd -and $pe[$nameEnd] -ne 0) { $nameEnd++ }
    if ($nameEnd -eq $stringsEnd) {
        throw 'Unterminated PE resource file name.'
    }
    $name = [Text.Encoding]::UTF8.GetString($pe, $nameOffset, $nameEnd - $nameOffset)
    if (-not $inputs.ContainsKey($name)) {
        throw "Unexpected PE resource file $name."
    }

    $records = @{}
    for ($i = 0; $i -lt $count; $i++) {
        $index = [int]$startIndex + $i
        if ($seenRecords.ContainsKey($index)) {
            throw 'Overlapping PE resource file ranges.'
        }
        $seenRecords[$index] = $true
        $offset = $resourcesStart + 8 * $index
        $key = [BitConverter]::ToInt16($pe, $offset)
        if ($records.ContainsKey($key)) {
            throw "Duplicate PE resource $key in $name."
        }
        $records[$key] = $offset
    }

    $reader = [IO.BinaryReader]::new([IO.File]::OpenRead($inputs[$name]))
    try {
        $magic = $reader.ReadUInt32()
        $version = $reader.ReadUInt32()
        $headerSize = $reader.ReadUInt32()
        $recordSize = $reader.ReadUInt32()
        $inputCount = $reader.ReadUInt32()
        if ($magic -ne 0xF995B0A8L -or $version -ne 2 -or $headerSize -lt 20 -or
            $recordSize -lt 8 -or $inputCount -ne $count) {
            throw "Invalid .nanoresources header or count for $name."
        }
        $payloadOffset = [long]$headerSize + [long]$recordSize * $count
        for ($i = 0; $i -lt $count; $i++) {
            $reader.BaseStream.Position = [long]$headerSize + [long]$recordSize * $i
            $id = $reader.ReadInt16()
            $kind = $reader.ReadByte()
            $null = $reader.ReadByte()
            $size = $reader.ReadUInt32()
            $key = "$id/$kind"
            if (-not $records.ContainsKey($id) -or $pe[$records[$id] + 2] -ne $kind) {
                throw "PE is missing resource $key in $name."
            }
            $offset = $records[$id]
            $peOffset = [long]$dataStart + [BitConverter]::ToUInt32($pe, $offset + 4)
            $nextOffset = [long]$dataStart + [BitConverter]::ToUInt32($pe, $offset + 12)
            $length = $nextOffset - $peOffset - ($pe[$offset + 11] -band 0x03)
            if ($length -ne $size -or $payloadOffset + $size -gt $reader.BaseStream.Length -or
                $peOffset -lt $dataStart -or $peOffset + $size -gt $dataEnd) {
                throw "Invalid PE resource length or bounds for $key in $name."
            }
            $reader.BaseStream.Position = $payloadOffset
            $expected = $reader.ReadBytes([int]$size)
            for ($j = 0; $j -lt $expected.Length; $j++) {
                if ($pe[$peOffset + $j] -ne $expected[$j]) {
                    throw "PE resource $key differs from $name at byte $j."
                }
            }
            $payloadOffset += $size
            $records.Remove($id)
        }
        if ($records.Count -ne 0 -or $payloadOffset -ne $reader.BaseStream.Length) {
            throw "Resource file $name does not match its PE records."
        }
    }
    finally {
        $reader.Dispose()
    }
    $null = $inputs.Remove($name)
    Write-Host "Verified $count resource IDs, kinds, and payloads from $name."
}
if ($inputs.Count -ne 0 -or $seenRecords.Count -ne $recordCount) {
    throw 'PE resource files do not cover the expected resources.'
}
