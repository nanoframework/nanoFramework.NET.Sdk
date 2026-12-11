[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release',

    [string]$PackageDirectory = (Join-Path $PSScriptRoot 'artifacts'),
    [string]$MdpPackageDirectory = '',
    [string]$MdpVersion = '',
    [string]$UnsupportedCoreMSBuild = ''
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

if ([string]::IsNullOrWhiteSpace($MdpPackageDirectory) -ne [string]::IsNullOrWhiteSpace($MdpVersion)) {
    throw 'Specify both -MdpPackageDirectory and -MdpVersion for a local MDP candidate.'
}
if (-not [string]::IsNullOrWhiteSpace($MdpPackageDirectory)) {
    $MdpPackageDirectory = (Resolve-Path -LiteralPath $MdpPackageDirectory).Path
}
if (-not [string]::IsNullOrWhiteSpace($UnsupportedCoreMSBuild)) {
    $UnsupportedCoreMSBuild = (Resolve-Path -LiteralPath $UnsupportedCoreMSBuild).Path
}
$mdpArguments = @()
if (-not [string]::IsNullOrWhiteSpace($MdpVersion)) {
    $mdpArguments += "/p:NanoMdpVersion=$MdpVersion"
}

$repositoryDirectory = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$smokeTestProject = Join-Path $PSScriptRoot 'SmokeTest.csproj'
$sdkProject = Join-Path $repositoryDirectory 'nanoFramework.NET.Sdk\nanoFramework.NET.Sdk.csproj'
$globalJsonPath = Join-Path $PSScriptRoot 'global.json'
$sdkResolverConfigPath = Join-Path $PSScriptRoot 'NuGet.Config'
$nugetConfigPath = Join-Path $PSScriptRoot 'NuGet.Azdo.Config'
$globalJsonExisted = Test-Path -LiteralPath $globalJsonPath
$sdkResolverConfigExisted = Test-Path -LiteralPath $sdkResolverConfigPath
$nugetConfigExisted = Test-Path -LiteralPath $nugetConfigPath
$originalNuGetPackages = $env:NUGET_PACKAGES
$originalMdpTaskPath = $env:NF_MDP_MSBUILDTASK_PATH
$originalBuildTaskPath = $env:NF_MSBUILDTASK_PATH
$isolatedNuGetPackages = Join-Path ([System.IO.Path]::GetTempPath()) ('nf-smoketest-nuget-' + [Guid]::NewGuid().ToString('N'))
$globalJsonBackup = if ($globalJsonExisted) {
    [System.IO.File]::ReadAllBytes($globalJsonPath)
}
else {
    $null
}
$sdkResolverConfigBackup = if ($sdkResolverConfigExisted) {
    [System.IO.File]::ReadAllBytes($sdkResolverConfigPath)
}
else {
    $null
}
$nugetConfigBackup = if ($nugetConfigExisted) {
    [System.IO.File]::ReadAllBytes($nugetConfigPath)
}
else {
    $null
}

$null = New-Item -ItemType Directory -Path $PackageDirectory -Force
$resolvedPackageDirectory = (Resolve-Path -LiteralPath $PackageDirectory).Path

Push-Location $repositoryDirectory
try {
    [Environment]::SetEnvironmentVariable('NF_MDP_MSBUILDTASK_PATH', $null, 'Process')
    [Environment]::SetEnvironmentVariable('NF_MSBUILDTASK_PATH', $null, 'Process')

    & dotnet pack $sdkProject --configuration $Configuration --output $resolvedPackageDirectory
    if ($LASTEXITCODE -ne 0) {
        throw "Packing the SDK failed with exit code $LASTEXITCODE."
    }

    Set-Location $PSScriptRoot
    & (Join-Path $PSScriptRoot 'Create-NuGetConfig.ps1') `
        -PackageDirectory $resolvedPackageDirectory `
        -SmokeTestDirectory $PSScriptRoot `
        -MdpPackageDirectory $MdpPackageDirectory `
        -UsePackageVersion `
        -ForceGlobalJson `
        -ForceNuGetConfig

    $env:NUGET_PACKAGES = $isolatedNuGetPackages

    & dotnet restore $smokeTestProject --configfile $nugetConfigPath @mdpArguments
    if ($LASTEXITCODE -ne 0) {
        throw "Restoring SmokeTest failed with exit code $LASTEXITCODE."
    }

    $sdkPackage = Get-ChildItem -LiteralPath $resolvedPackageDirectory -Filter 'nanoFramework.NET.Sdk.*.nupkg' -File |
        Where-Object { $_.Name -notlike '*.snupkg' -and $_.Name -notlike '*.symbols.nupkg' } |
        Sort-Object LastWriteTime -Descending |
        Select-Object -First 1
    $sdkVersionMatch = [regex]::Match($sdkPackage.BaseName, '^nanoFramework\.NET\.Sdk\.(.+)$')
    if (-not $sdkVersionMatch.Success) {
        throw "Couldn't infer SDK version from package '$($sdkPackage.Name)'."
    }

    $sdkVersion = $sdkVersionMatch.Groups[1].Value
    $resolvedSdkPackageDirectory = Join-Path $isolatedNuGetPackages "nanoframework.net.sdk\$sdkVersion"
    $resolvedSdkPackage = Join-Path $resolvedSdkPackageDirectory "nanoframework.net.sdk.$sdkVersion.nupkg"
    if (-not (Test-Path -LiteralPath $resolvedSdkPackage -PathType Leaf)) {
        throw "The freshly packed SDK wasn't restored into the isolated NuGet cache: $resolvedSdkPackage"
    }

    $packedHash = (Get-FileHash -LiteralPath $sdkPackage.FullName -Algorithm SHA256).Hash
    $restoredHash = (Get-FileHash -LiteralPath $resolvedSdkPackage -Algorithm SHA256).Hash
    if ($packedHash -ne $restoredHash) {
        throw "The SDK package in the isolated NuGet cache doesn't match the freshly packed package '$($sdkPackage.Name)'."
    }

    foreach ($path in @('tasks\net472\nanoFramework.Tools.BuildTasks.dll',
                        'tasks\net10.0\nanoFramework.Tools.BuildTasks.dll',
                        'tasks\net10.0\nanoFramework.Tools.BuildTasks.deps.json')) {
        if (-not (Test-Path -LiteralPath (Join-Path $resolvedSdkPackageDirectory $path) -PathType Leaf)) {
            throw "SDK package is missing $path."
        }
    }
    $taskDirectory = Join-Path $resolvedSdkPackageDirectory 'tasks\net10.0'
    $dependencies = Get-Content -LiteralPath (Join-Path $taskDirectory 'nanoFramework.Tools.BuildTasks.deps.json') -Raw | ConvertFrom-Json
    $target = $dependencies.targets.($dependencies.runtimeTarget.name)
    foreach ($library in $target.PSObject.Properties) {
        $runtime = $library.Value.PSObject.Properties['runtime']
        if ($null -ne $runtime) {
            foreach ($asset in $runtime.Value.PSObject.Properties) {
                $assetName = [IO.Path]::GetFileName($asset.Name)
                if (-not (Test-Path -LiteralPath (Join-Path $taskDirectory $assetName) -PathType Leaf)) {
                    throw "SDK package is missing runtime asset $assetName from its task dependency metadata."
                }
            }
        }
    }
    if (Get-ChildItem -LiteralPath (Join-Path $resolvedSdkPackageDirectory 'tasks') -Filter 'Microsoft.Build*.dll' -File -Recurse) {
        throw 'SDK package must not include host-owned Microsoft.Build assemblies.'
    }
    if (Get-ChildItem -LiteralPath (Join-Path $resolvedSdkPackageDirectory 'tasks') -Filter '*ImageSharp*' -File -Recurse) {
        throw 'SDK package must not include ImageSharp.'
    }
    foreach ($rid in @('win-x86', 'win-x64', 'win-arm64', 'osx', 'linux-x64', 'linux-arm64',
                      'linux-arm', 'linux-musl-x64', 'linux-musl-arm64', 'linux-musl-arm')) {
        $library = if ($rid.StartsWith('win-')) { 'libSkiaSharp.dll' }
                   elseif ($rid -eq 'osx') { 'libSkiaSharp.dylib' }
                   else { 'libSkiaSharp.so' }
        $nativePath = Join-Path $taskDirectory "runtimes\$rid\native\$library"
        if (-not (Test-Path -LiteralPath $nativePath -PathType Leaf)) {
            throw "SDK package is missing native asset for $rid."
        }
    }
    foreach ($architecture in @('x86', 'x64', 'arm64')) {
        if (-not (Test-Path -LiteralPath (Join-Path $resolvedSdkPackageDirectory "tasks\net472\$architecture\libSkiaSharp.dll") -PathType Leaf)) {
            throw "SDK package is missing the framework native asset for $architecture."
        }
    }
    foreach ($framework in @('net10.0', 'net472')) {
        foreach ($notice in @('LICENSE.txt', 'THIRD-PARTY-NOTICES.txt')) {
            if (-not (Test-Path -LiteralPath (Join-Path $resolvedSdkPackageDirectory "tasks\$framework\licenses\SkiaSharp\$notice") -PathType Leaf)) {
                throw "SDK package is missing the $framework SkiaSharp $notice."
            }
        }
    }

    if (-not [string]::IsNullOrWhiteSpace($UnsupportedCoreMSBuild)) {
        if (-not (Test-Path -LiteralPath $UnsupportedCoreMSBuild -PathType Leaf)) {
            throw "Unsupported Core MSBuild not found: $UnsupportedCoreMSBuild"
        }
        $probe = Join-Path $isolatedNuGetPackages 'host-probe.proj'
        $targetsPath = [System.Security.SecurityElement]::Escape((Join-Path $resolvedSdkPackageDirectory 'Sdk\nanoFramework.Mdp.targets'))
        [System.IO.File]::WriteAllText($probe, "<Project><Import Project=`"$targetsPath`" /></Project>")
        $hostOutput = & dotnet $UnsupportedCoreMSBuild $probe -nologo -t:_NanoCheckTaskHost 2>&1 | Out-String
        if ($LASTEXITCODE -eq 0 -or $hostOutput -notmatch 'NFSDK0003') {
            throw "An unsupported Core MSBuild host did not report NFSDK0003:`n$hostOutput"
        }
    }

    if (-not [string]::IsNullOrWhiteSpace($MdpVersion)) {
        $candidate = Join-Path $MdpPackageDirectory "nanoFramework.Tools.MetadataProcessor.MsBuildTask.$MdpVersion.nupkg"
        $restoredCandidate = Join-Path $isolatedNuGetPackages "nanoframework.tools.metadataprocessor.msbuildtask\$MdpVersion\nanoframework.tools.metadataprocessor.msbuildtask.$MdpVersion.nupkg"
        if (-not (Test-Path -LiteralPath $candidate -PathType Leaf) -or
            -not (Test-Path -LiteralPath $restoredCandidate -PathType Leaf) -or
            (Get-FileHash -LiteralPath $candidate -Algorithm SHA256).Hash -ne (Get-FileHash -LiteralPath $restoredCandidate -Algorithm SHA256).Hash) {
            throw 'The restored MDP package does not match the specified local candidate.'
        }
    }

    Write-Host "Verified SmokeTest uses freshly packed SDK package: $($sdkPackage.Name) (SHA256 $packedHash)"

    & dotnet build $smokeTestProject --configuration $Configuration --no-restore @mdpArguments
    if ($LASTEXITCODE -ne 0) {
        throw "Building SmokeTest failed with exit code $LASTEXITCODE."
    }

    & (Join-Path $PSScriptRoot 'Verify-Parity.ps1') `
        -Project $smokeTestProject `
        -Configuration $Configuration `
        -MdpVersion $MdpVersion
}
finally {
    try {
        [Environment]::SetEnvironmentVariable('NF_MDP_MSBUILDTASK_PATH', $originalMdpTaskPath, 'Process')
        [Environment]::SetEnvironmentVariable('NF_MSBUILDTASK_PATH', $originalBuildTaskPath, 'Process')
        if ($null -eq $originalNuGetPackages) {
            Remove-Item Env:\NUGET_PACKAGES -ErrorAction SilentlyContinue
        }
        else {
            $env:NUGET_PACKAGES = $originalNuGetPackages
        }
    }
    finally {
        try {
            if (Test-Path -LiteralPath $isolatedNuGetPackages) {
                Remove-Item -LiteralPath $isolatedNuGetPackages -Recurse -Force
            }
        }
        finally {
            try {
                if ($globalJsonExisted) {
                    [System.IO.File]::WriteAllBytes($globalJsonPath, $globalJsonBackup)
                }
                elseif (Test-Path -LiteralPath $globalJsonPath) {
                    Remove-Item -LiteralPath $globalJsonPath -Force
                }
            }
            finally {
                try {
                    if ($sdkResolverConfigExisted) {
                        [System.IO.File]::WriteAllBytes($sdkResolverConfigPath, $sdkResolverConfigBackup)
                    }
                    elseif (Test-Path -LiteralPath $sdkResolverConfigPath) {
                        Remove-Item -LiteralPath $sdkResolverConfigPath -Force
                    }
                }
                finally {
                    try {
                        if ($nugetConfigExisted) {
                            [System.IO.File]::WriteAllBytes($nugetConfigPath, $nugetConfigBackup)
                        }
                        elseif (Test-Path -LiteralPath $nugetConfigPath) {
                            Remove-Item -LiteralPath $nugetConfigPath -Force
                        }
                    }
                    finally {
                        Pop-Location
                    }
                }
            }
        }
    }
}
