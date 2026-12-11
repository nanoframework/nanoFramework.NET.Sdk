[CmdletBinding()]
param()

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$root = Join-Path ([IO.Path]::GetTempPath()) ('nf-smoke-isolation-' + [Guid]::NewGuid().ToString('N'))
$smoke = Join-Path $root 'test\SmokeTest'
$feed = Join-Path $root 'feed'
$originalMdp = [Environment]::GetEnvironmentVariable('NF_MDP_MSBUILDTASK_PATH', 'Process')
$originalTasks = [Environment]::GetEnvironmentVariable('NF_MSBUILDTASK_PATH', 'Process')

try {
    $null = New-Item -ItemType Directory -Path $smoke, $feed -Force
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Create-NuGetConfig.ps1'), (Join-Path $PSScriptRoot 'Run-SmokeTest.ps1') -Destination $smoke
    '{"sdk":{"version":"10.0.400","rollForward":"latestPatch","allowPrerelease":false}}' |
        Set-Content -LiteralPath (Join-Path $root 'global.json')
    '{"msbuild-sdks":{"nanoFramework.NET.Sdk":"1.0.0-test"}}' |
        Set-Content -LiteralPath (Join-Path $smoke 'global.json')
    $null = New-Item -ItemType File -Path (Join-Path $feed 'nanoFramework.NET.Sdk.1.0.0-test.nupkg')

    & (Join-Path $smoke 'Create-NuGetConfig.ps1') -PackageDirectory $feed -UsePackageVersion
    $settings = Get-Content -LiteralPath (Join-Path $smoke 'global.json') -Raw | ConvertFrom-Json
    if ($settings.sdk.version -ne '10.0.400' -or $settings.sdk.rollForward -ne 'latestPatch' -or
        $settings.sdk.allowPrerelease -ne $false -or $settings.'msbuild-sdks'.'nanoFramework.NET.Sdk' -ne '1.0.0-test') {
        throw 'Generated global.json did not preserve the repository .NET SDK selection.'
    }

    '{"sdk":{"version":"10.0.401","rollForward":"disable"},"msbuild-sdks":{"nanoFramework.NET.Sdk":"1.0.0-test"}}' |
        Set-Content -LiteralPath (Join-Path $smoke 'global.json')
    & (Join-Path $smoke 'Create-NuGetConfig.ps1') -PackageDirectory $feed -UsePackageVersion -ForceGlobalJson -ForceNuGetConfig
    $settings = Get-Content -LiteralPath (Join-Path $smoke 'global.json') -Raw | ConvertFrom-Json
    if ($settings.sdk.version -ne '10.0.401' -or $settings.sdk.rollForward -ne 'disable') {
        throw 'Generated global.json did not preserve the existing smoke .NET SDK selection.'
    }

    [Environment]::SetEnvironmentVariable('NF_MDP_MSBUILDTASK_PATH', 'mdp-override', 'Process')
    [Environment]::SetEnvironmentVariable('NF_MSBUILDTASK_PATH', 'tasks-override', 'Process')
    function global:dotnet {
        if ($env:NF_MDP_MSBUILDTASK_PATH -or $env:NF_MSBUILDTASK_PATH) {
            throw 'The smoke runner retained a task-path override.'
        }
        if ((Get-Location).Path -ne $root) {
            throw 'The smoke runner did not pack from the repository SDK selection.'
        }
        $global:LASTEXITCODE = 1
    }
    try {
        & (Join-Path $smoke 'Run-SmokeTest.ps1') -PackageDirectory $feed
        throw 'Expected the simulated pack failure.'
    }
    catch {
        if ($_.Exception.Message -notmatch 'Packing the SDK failed with exit code 1') {
            throw
        }
    }
    if ($env:NF_MDP_MSBUILDTASK_PATH -ne 'mdp-override' -or $env:NF_MSBUILDTASK_PATH -ne 'tasks-override') {
        throw 'The smoke runner did not restore the task-path overrides after failure.'
    }
    Write-Host 'Smoke isolation checks passed.'
}
finally {
    Remove-Item Function:\dotnet -ErrorAction SilentlyContinue
    [Environment]::SetEnvironmentVariable('NF_MDP_MSBUILDTASK_PATH', $originalMdp, 'Process')
    [Environment]::SetEnvironmentVariable('NF_MSBUILDTASK_PATH', $originalTasks, 'Process')
    if (Test-Path -LiteralPath $root) {
        Remove-Item -LiteralPath $root -Recurse -Force
    }
}
