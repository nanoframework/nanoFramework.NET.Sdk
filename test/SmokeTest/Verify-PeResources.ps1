[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$PePath,
    [Parameter(Mandatory = $true)]
    [string]$ResourcePath
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

# NFMRK2 little-endian table indices, as emitted by MDP's nanoAssemblyBuilder.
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
$filesStart = Get-TableStart 16
$filesEnd = (Get-TableStart 17) - $pe[108 + 16]
if ($resourcesEnd -le $resourcesStart -or $filesEnd - $filesStart -lt 24) {
    throw 'PE contains no imported resources. Check MDP ImportResources support; generating .nanoresources alone is insufficient.'
}
if (($resourcesEnd - $resourcesStart) % 8 -ne 0 -or $dataEnd -lt $dataStart) {
    throw 'Invalid PE resource table layout.'
}

$records = @{}
$peResourceRecords = @()
for ($offset = $resourcesStart; $offset -lt $resourcesEnd; $offset += 8) {
    $id = [BitConverter]::ToInt16($pe, $offset)
    $kind = $pe[$offset + 2]
    $dataOffset = [long][BitConverter]::ToUInt32($pe, $offset + 4) + $dataStart
    $peResourceRecords += [pscustomobject]@{
        Offset = $dataOffset
        Padding = $pe[$offset + 3] -band 0x03
    }
    if ($kind -eq 0 -and $id -eq 0x7FFF) {
        if ($offset + 8 -ne $resourcesEnd -or $dataOffset -ne $dataEnd) {
            throw 'Invalid PE resource sentinel.'
        }
        continue
    }
    if ($offset + 8 -eq $resourcesEnd) {
        throw 'PE resource sentinel is missing.'
    }
    $key = "$id/$kind"
    if ($records.ContainsKey($key)) {
        throw "Duplicate PE resource $key."
    }
    $records[$key] = $peResourceRecords.Count - 1
}

$reader = [IO.BinaryReader]::new([IO.File]::OpenRead((Resolve-Path -LiteralPath $ResourcePath).Path))
try {
    $magic = $reader.ReadUInt32()
    $version = $reader.ReadUInt32()
    $headerSize = $reader.ReadUInt32()
    $recordSize = $reader.ReadUInt32()
    $count = $reader.ReadUInt32()
    if ($magic -ne 0xF995B0A8L -or $version -ne 2 -or $headerSize -lt 20 -or $recordSize -lt 8 -or $count -eq 0) {
        throw 'Invalid or empty .nanoresources input.'
    }
    if ($records.Count -ne $count -or [BitConverter]::ToUInt32($pe, $filesStart + 12) -ne $count) {
        throw 'PE resource count does not match the single-file smoke fixture.'
    }
    $payloadOffset = [long]$headerSize + [long]$recordSize * $count
    for ($i = 0; $i -lt $count; $i++) {
        $reader.BaseStream.Position = [long]$headerSize + [long]$recordSize * $i
        $id = $reader.ReadInt16()
        $kind = $reader.ReadByte()
        $null = $reader.ReadByte()
        $size = $reader.ReadUInt32()
        $key = "$id/$kind"
        if (-not $records.ContainsKey($key)) {
            throw "PE is missing resource $key."
        }
        $recordIndex = $records[$key]
        $peOffset = $peResourceRecords[$recordIndex].Offset
        $nextRecord = $peResourceRecords[$recordIndex + 1]
        $peResourceLength = $nextRecord.Offset - $peOffset - $nextRecord.Padding
        if ($peResourceLength -ne $size) {
            throw "PE resource $key has length $peResourceLength; expected $size."
        }
        if ($payloadOffset + $size -gt $reader.BaseStream.Length -or
            $peOffset -lt $dataStart -or $peOffset + $size -gt $dataEnd) {
            throw "Resource $key extends beyond its data section."
        }
        $reader.BaseStream.Position = $payloadOffset
        $expected = $reader.ReadBytes([int]$size)
        for ($j = 0; $j -lt $expected.Length; $j++) {
            if ($pe[$peOffset + $j] -ne $expected[$j]) {
                throw "PE resource $key differs from the SDK payload at byte $j."
            }
        }
        $payloadOffset += $size
    }
    Write-Host "Verified $count resource IDs, kinds, and payloads in the final PE."
}
finally {
    $reader.Dispose()
}
