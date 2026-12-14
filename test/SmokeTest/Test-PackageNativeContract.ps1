[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$PackageDirectory,
    [string]$MSBuildPath = ''
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$packageDirectory = (Resolve-Path -LiteralPath $PackageDirectory).Path
$root = Join-Path ([IO.Path]::GetTempPath()) ('nf-package-contract-' + [Guid]::NewGuid().ToString('N'))
$originalPackages = $env:NUGET_PACKAGES
$originalMdp = $env:NF_MDP_MSBUILDTASK_PATH
$originalTasks = $env:NF_MSBUILDTASK_PATH
$originalHash = $env:NF_NATIVE_CONTRACT_HASH
$null = New-Item -ItemType Directory -Path $root
Write-Host "Package contract test directory: $root"

function Invoke-Dotnet([string[]]$arguments, [bool]$expectFailure = $false, [string]$errorPattern = '') {
    $output = & dotnet @arguments 2>&1 | Out-String
    if (($LASTEXITCODE -eq 0) -eq $expectFailure -or
        ($expectFailure -and $output -notmatch $errorPattern)) {
        throw "Unexpected dotnet result for $($arguments -join ' '):`n$output"
    }
}

function Read-PackageMetadata([string]$path) {
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $archive = [IO.Compression.ZipFile]::OpenRead($path)
    try {
        $entry = @($archive.Entries | Where-Object { $_.FullName -like '*.nuspec' })
        if ($entry.Count -ne 1) { throw "Expected one nuspec in $path." }
        $reader = [IO.StreamReader]::new($entry[0].Open())
        try {
            [xml]$nuspec = $reader.ReadToEnd()
            return $nuspec.package.metadata
        }
        finally { $reader.Dispose() }
    }
    finally { $archive.Dispose() }
}

function Read-NativeHash([string]$path) {
    $bytes = [IO.File]::ReadAllBytes($path)
    if ($bytes.Length -lt 24 -or [Text.Encoding]::ASCII.GetString($bytes, 0, 8) -cne "NFMRK2`0`0") {
        throw "Invalid nanoFramework PE header in $path."
    }
    return '0x{0:X8}' -f [BitConverter]::ToUInt32($bytes, 20)
}

function Assert-Metadata([string]$package, [string]$hash) {
    $metadata = Read-PackageMetadata $package
    if (-not $metadata.description.StartsWith("Author's description; preserved.") -or
        $metadata.tags -notmatch '(^|\s)authored(\s|$)') {
        throw "Project-authored metadata was not preserved in $package."
    }
    if ($hash -eq '0x00000000') {
        if ($metadata.description -match 'native contract hash' -or $metadata.tags -match 'nfnc-') {
            throw "Managed-only package has native contract metadata: $package"
        }
    }
    elseif (-not $metadata.description.Contains("native contract hash $hash.") -or
            $metadata.tags -notmatch "(^|\s)nfnc-$hash(\s|$)") {
        throw "Native contract metadata does not match $hash in $package."
    }
}

try {
    $env:NUGET_PACKAGES = Join-Path $root 'packages'
    [Environment]::SetEnvironmentVariable('NF_MDP_MSBUILDTASK_PATH', $null, 'Process')
    [Environment]::SetEnvironmentVariable('NF_MSBUILDTASK_PATH', $null, 'Process')
    $env:NF_NATIVE_CONTRACT_HASH = '0xDEADBEEF'
    $testRoot = Join-Path $root 'test'
    $smoke = Join-Path $testRoot 'SmokeTest'
    $managed = Join-Path $testRoot 'Managed'
    $null = New-Item -ItemType Directory -Path $smoke, $managed -Force
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot '..\..\global.json') -Destination $root
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Create-NuGetConfig.ps1') -Destination $smoke
    & (Join-Path $smoke 'Create-NuGetConfig.ps1') -PackageDirectory $packageDirectory `
        -SmokeTestDirectory $testRoot -UsePackageVersion -ForceGlobalJson -ForceNuGetConfig

    [xml]$smokeProject = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'SmokeTest.csproj') -Raw
    $coreVersion = $smokeProject.SelectSingleNode('/Project/PropertyGroup/NanoSmokeCoreLibraryVersion').InnerText
    if ([string]::IsNullOrWhiteSpace($coreVersion)) { throw 'CoreLibrary fixture version not found.' }

    foreach ($project in @('Native', 'Managed')) {
        $directory = if ($project -eq 'Native') { $smoke } else { $managed }
        $projectXml = @"
<Project Sdk="nanoFramework.NET.Sdk">
  <PropertyGroup>
    <Description>Author's description; preserved.</Description>
    <PackageTags>authored;fixture</PackageTags>
  </PropertyGroup>
  <ItemGroup><PackageReference Include="nanoFramework.CoreLibrary" Version="$coreVersion" /></ItemGroup>
</Project>
"@
        [IO.File]::WriteAllText((Join-Path $directory "$project.csproj"), $projectXml)
        $code = if ($project -eq 'Native') {
            'using System.Runtime.CompilerServices; public class Native { [MethodImpl(MethodImplOptions.InternalCall)] public extern void Call(); }'
        }
        else {
            'using System.Runtime.CompilerServices; public class OtherNative { [MethodImpl(MethodImplOptions.InternalCall)] public extern int Other(int value); }'
        }
        [IO.File]::WriteAllText((Join-Path $directory 'Class.cs'), $code)
    }

    Push-Location $testRoot
    try {
        $nativeProject = Join-Path $smoke 'Native.csproj'
        $managedProject = Join-Path $managed 'Managed.csproj'
        $intermediatePe = Join-Path $smoke 'obj\Release\netnano1.0\Native.pe'
        $outputPe = Join-Path $smoke 'bin\Release\netnano1.0\Native.pe'
        $nativePackage = Join-Path $smoke 'bin\Release\Native.1.0.0.nupkg'
        $managedPackage = Join-Path $managed 'bin\Release\Managed.1.0.0.nupkg'

        Invoke-Dotnet @('pack', $nativeProject, '-c', 'Release', '-v:quiet')
        $nativeHash = Read-NativeHash $intermediatePe
        if ($nativeHash -ne '0x5ADB192B') {
            throw "Expected a native hash, got '$nativeHash'."
        }
        Assert-Metadata $nativePackage $nativeHash
        Invoke-Dotnet @('pack', $nativeProject, '-c', 'Release', '--no-build', '-v:quiet')
        Assert-Metadata $nativePackage $nativeHash
        $resultTime = (Get-Item -LiteralPath $intermediatePe).LastWriteTimeUtc
        Invoke-Dotnet @('build', $nativeProject, '-c', 'Release', '--no-restore', '-v:quiet')
        if ((Get-Item -LiteralPath $intermediatePe).LastWriteTimeUtc -ne $resultTime) {
            throw 'An unchanged build unnecessarily regenerated the PE.'
        }
        Invoke-Dotnet @('build', $managedProject, '-c', 'Release', '-p:GeneratePackageOnBuild=true', '-v:quiet')
        $otherHash = Read-NativeHash (Join-Path $managed 'obj\Release\netnano1.0\Managed.pe')
        if ($otherHash -eq '0x00000000' -or $otherHash -eq $nativeHash) {
            throw 'The second native project did not produce its own distinct contract hash.'
        }
        Assert-Metadata $managedPackage $otherHash
        [IO.File]::WriteAllText((Join-Path $managed 'Class.cs'), 'public class Managed { public static int Value() => 1; }')
        Invoke-Dotnet @('pack', $managedProject, '-c', 'Release', '-v:quiet')
        Assert-Metadata $managedPackage '0x00000000'
        Invoke-Dotnet @('pack', $nativeProject, '-c', 'Release', '--no-build', '-v:quiet')
        Assert-Metadata $nativePackage $nativeHash

        if (-not [string]::IsNullOrWhiteSpace($MSBuildPath)) {
            $msbuildOutput = & $MSBuildPath $nativeProject '-t:Rebuild' '-p:Configuration=Release' '-v:quiet' 2>&1 | Out-String
            if ($LASTEXITCODE -ne 0) { throw "Visual Studio rebuild failed:`n$msbuildOutput" }
            $msbuildOutput = & $MSBuildPath $nativeProject '-t:Pack' '-p:Configuration=Release' '-p:NoBuild=true' '-v:quiet' 2>&1 | Out-String
            if ($LASTEXITCODE -ne 0) { throw "Visual Studio no-build pack failed:`n$msbuildOutput" }
            Assert-Metadata $nativePackage $nativeHash
        }

        Invoke-Dotnet @('pack', $nativeProject, '-c', 'Debug', '--no-build', '-v:quiet') $true 'generated PE is missing'
        Invoke-Dotnet @('pack', $nativeProject, '-c', 'Debug', '-v:quiet')
        $debugHash = Read-NativeHash (Join-Path $smoke 'obj\Debug\netnano1.0\Native.pe')
        Assert-Metadata (Join-Path $smoke 'bin\Debug\Native.1.0.0.nupkg') $debugHash

        $globalOutput = Join-Path $root 'global-tags'
        Invoke-Dotnet @('pack', $nativeProject, '-c', 'Release', '--no-build', '-p:PackageTags=global', '-o', $globalOutput, '-v:quiet')
        $globalMetadata = Read-PackageMetadata (Join-Path $globalOutput 'Native.1.0.0.nupkg')
        if ($globalMetadata.tags -notmatch '(^|\s)global(\s|$)' -or
            $globalMetadata.tags -notmatch "(^|\s)nfnc-$nativeHash(\s|$)") {
            throw 'Command-line package tags were not preserved and augmented.'
        }
        Invoke-Dotnet @('pack', $nativeProject, '-c', 'Release', '--no-build', '-p:PackageTags=nfnc-0xDEADBEEF', '-o', $globalOutput, '-v:quiet') $true 'PackageTags contains a native contract tag inconsistent'
        Invoke-Dotnet @('pack', $nativeProject, '-c', 'Release', '--no-build', "-p:PackageTags=nfnc-$nativeHash", '-o', $globalOutput, '-v:quiet')
        $matchingTags = (Read-PackageMetadata (Join-Path $globalOutput 'Native.1.0.0.nupkg')).tags
        if (@($matchingTags -split '\s+' | Where-Object { $_ -eq "nfnc-$nativeHash" }).Count -ne 1) {
            throw 'Matching native contract tag was duplicated.'
        }
        Invoke-Dotnet @('pack', $managedProject, '-c', 'Release', '--no-build', '-p:PackageTags=nfnc-0xDEADBEEF', '-v:quiet') $true 'PackageTags contains a native contract tag inconsistent'
        $savedPe = [IO.File]::ReadAllBytes($outputPe)
        $invalidPe = [byte[]]$savedPe.Clone()
        $invalidPe[0] = 0
        [IO.File]::WriteAllBytes($intermediatePe, $invalidPe)
        [IO.File]::WriteAllBytes($outputPe, $invalidPe)
        Invoke-Dotnet @('pack', $nativeProject, '-c', 'Release', '--no-build', '-v:quiet') $true 'Invalid nanoFramework PE header'
        [IO.File]::WriteAllBytes($intermediatePe, $savedPe)
        [IO.File]::WriteAllBytes($outputPe, $savedPe)
        Remove-Item -LiteralPath $intermediatePe
        Invoke-Dotnet @('pack', $nativeProject, '-c', 'Release', '--no-build', '-v:quiet') $true 'generated PE is missing'
        [IO.File]::WriteAllBytes($intermediatePe, $savedPe)
        Remove-Item -LiteralPath $outputPe
        Invoke-Dotnet @('pack', $nativeProject, '-c', 'Release', '--no-build', '-v:quiet') $true 'generated PE is missing'
        [IO.File]::WriteAllBytes($outputPe, $savedPe)
        $changedPe = [byte[]]$savedPe.Clone()
        $changedPe[$changedPe.Length - 1] = $changedPe[$changedPe.Length - 1] -bxor 1
        [IO.File]::WriteAllBytes($outputPe, $changedPe)
        Invoke-Dotnet @('pack', $nativeProject, '-c', 'Release', '--no-build', '-v:quiet') $true 'intermediate and output PE files do not match'
        [IO.File]::WriteAllBytes($outputPe, $savedPe)

        [IO.File]::WriteAllText((Join-Path $smoke 'Class.cs'), 'public class Native { public static int Value() => 1; }')
        Invoke-Dotnet @('pack', $nativeProject, '-c', 'Release', '-v:quiet')
        Assert-Metadata $nativePackage '0x00000000'
        Invoke-Dotnet @('pack', $nativeProject, '-c', 'Release', '--no-build', '-v:quiet')
        Assert-Metadata $nativePackage '0x00000000'
        Write-Host 'Package native contract checks passed.'
    }
    finally { Pop-Location }
}
finally {
    [Environment]::SetEnvironmentVariable('NUGET_PACKAGES', $originalPackages, 'Process')
    [Environment]::SetEnvironmentVariable('NF_MDP_MSBUILDTASK_PATH', $originalMdp, 'Process')
    [Environment]::SetEnvironmentVariable('NF_MSBUILDTASK_PATH', $originalTasks, 'Process')
    [Environment]::SetEnvironmentVariable('NF_NATIVE_CONTRACT_HASH', $originalHash, 'Process')
    if (Test-Path -LiteralPath $root) { Remove-Item -LiteralPath $root -Recurse -Force }
}
