[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$TasksDirectory,
    [string]$MSBuildPath = ''
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$root = Join-Path ([IO.Path]::GetTempPath()) ('nf-binary-output-' + [Guid]::NewGuid().ToString('N'))
$targetsPath = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\..\nanoFramework.NET.Sdk\Sdk\nanoFramework.Output.targets')).Path
$tasksPath = (Resolve-Path -LiteralPath $TasksDirectory).Path
$sourceHash = (Get-FileHash -LiteralPath $targetsPath).Hash
$null = New-Item -ItemType Directory -Path $root
Write-Host "Binary output test directory: $root"

function Invoke-Probe([string]$outputType) {
    $arguments = @(
        (Join-Path $root 'probe.proj'), '-nologo', '-v:minimal', '-t:Verify',
        "-p:OutputType=$outputType"
    )
    if ([string]::IsNullOrWhiteSpace($MSBuildPath)) {
        & dotnet msbuild @arguments
    }
    else {
        & $MSBuildPath @arguments
    }
    if ($LASTEXITCODE -ne 0) {
        throw "Binary output probe failed for $outputType with exit code $LASTEXITCODE."
    }
}

try {
    $copiedTargets = Join-Path $root 'nanoFramework.Output.targets'
    Copy-Item -LiteralPath $targetsPath -Destination $copiedTargets
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot '..\..\global.json') -Destination $root
    $escapedTasks = [Security.SecurityElement]::Escape($tasksPath + [IO.Path]::DirectorySeparatorChar)
    $project = @"
<Project>
  <PropertyGroup>
    <_NanoBuildTasksDir>$escapedTasks</_NanoBuildTasksDir>
    <NF_MSBUILDTASK_PATH></NF_MSBUILDTASK_PATH>
    <_NanoMdpCompileOutput>app.pe</_NanoMdpCompileOutput>
    <_NanoOutputAssembly>app</_NanoOutputAssembly>
    <TargetExt Condition="'`$(OutputType)' == 'Library'">.dll</TargetExt>
    <TargetExt Condition="'`$(OutputType)' != 'Library'">.exe</TargetExt>
  </PropertyGroup>
  <ItemGroup><ReferencePath Include="dependency.dll" /></ItemGroup>
  <Import Project="nanoFramework.Output.targets" />
  <Target Name="ResolveReferences" />
  <Target Name="GenerateNanoPeFile" />
  <Target Name="Verify" DependsOnTargets="NanoGenerateBinaryOutput">
    <WriteLinesToFile File="writes.txt" Lines="@(FileWrites)" Overwrite="true" />
  </Target>
</Project>
"@
    [IO.File]::WriteAllText((Join-Path $root 'probe.proj'), $project)
    [IO.File]::WriteAllBytes((Join-Path $root 'dependency.pe'), [byte[]](1, 2, 3))
    [IO.File]::WriteAllBytes((Join-Path $root 'app.pe'), [byte[]](4, 5))
    $library = Join-Path $root 'app.dll'
    [IO.File]::WriteAllBytes($library, [byte[]](0x4D, 0x5A, 10, 11))
    $libraryHash = (Get-FileHash -LiteralPath $library).Hash
    Push-Location $root
    try {
        $lock = [IO.File]::Open($library, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::Read)
        try {
            Invoke-Probe 'Library'
        }
        finally {
            $lock.Dispose()
        }
        if ((Get-FileHash -LiteralPath $library).Hash -ne $libraryHash -or
            -not [string]::IsNullOrWhiteSpace((Get-Content -LiteralPath 'writes.txt' -Raw))) {
            throw 'The binary output target modified or claimed the library DLL.'
        }
        foreach ($outputType in @('Exe', 'WinExe')) {
            Invoke-Probe $outputType
            $bytes = [IO.File]::ReadAllBytes((Join-Path $root 'app.bin'))
            if ([BitConverter]::ToString($bytes) -ne '01-02-03-00-04-05-00-00' -or
                (Get-Content -LiteralPath 'writes.txt' -Raw).Trim() -ne 'app.bin') {
                throw "Incorrect deployment binary or FileWrites for $outputType."
            }
        }
    }
    finally {
        Pop-Location
    }
    if ((Get-FileHash -LiteralPath $targetsPath).Hash -ne $sourceHash) {
        throw 'Source targets changed during the test.'
    }
    Write-Host 'Library output preservation and executable binary checks passed.'
}
finally {
    Remove-Item -LiteralPath $root -Recurse -Force
}
