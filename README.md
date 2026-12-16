# nanoFramework.Sdk

MSBuild SDK package for .NET nanoFramework projects. Enables building nanoFramework class libraries and applications using `dotnet build` and standard SDK-style project files.

## Overview

This SDK replaces the legacy MSBuild infrastructure previously bundled inside the Visual Studio extension (VSIX). It packages the nanoFramework build pipeline — C# compilation, metadata processing (IL→PE), resource generation, and binary output — into a standard NuGet-distributed MSBuild SDK.

## Usage

Create an SDK-style project file (`.csproj`):

```xml
<Project Sdk="nanoFramework.Sdk/0.1.0">

  <PropertyGroup>
    <OutputType>Library</OutputType>
    <RootNamespace>MyLibrary</RootNamespace>
    <AssemblyName>MyLibrary</AssemblyName>
  </PropertyGroup>

  <ItemGroup>
    <PackageReference Include="nanoFramework.CoreLibrary" Version="2.0.0-preview.52" />
  </ItemGroup>

</Project>
```

Build with the `dotnet` CLI:

```bash
dotnet build
dotnet pack
```

For SDK-generated NuGet metadata, packing a project with native methods appends
its native contract hash to the description and adds an `nfnc-` tag. Managed-only
projects receive neither. `dotnet pack --no-build` requires an existing build of
the same configuration and target framework; missing or inconsistent build
PE files are rejected. The hash is read from the generated PE; no CI variable
or hash sidecar is required. This integration requires a single target framework and
does not add native metadata to a custom `NuspecFile`. An existing `nfnc-` tag
must match the project's native contract, and is rejected for managed-only projects.

The SDK's modern build tasks require an MSBuild host running .NET 10 or later;
installing the runtime alone does not upgrade an older `dotnet` SDK's MSBuild.
Framework MSBuild uses the separate `net472` task payload. The SDK's source build
uses the .NET 10.0.4xx SDK. Visual Studio 2022 supports the 10.0.1xx SDK only
with the limitations in Microsoft's [SDK and Visual Studio compatibility matrix](https://learn.microsoft.com/en-us/dotnet/core/porting/versioning-sdk-msbuild-vs);
10.0.4xx requires Visual Studio 2026/MSBuild 18 or later. This does not change
the extension's legacy project support.

nanoFramework projects disable ClickOnce manifest generation by default; set
`GenerateManifests` explicitly in a project if it is required.

Deployment `.bin` bundles are generated only for executable projects. Library
builds preserve their managed DLLs and emit separate `.pe` and `.pdbx` files.

Or pin the SDK version in `global.json`:

```json
{
  "msbuild-sdks": {
    "nanoFramework.Sdk": "0.1.0"
  }
}
```

## Project Structure

```
nanoFramework.NET.Sdk/             SDK NuGet package (Sdk.props / Sdk.targets)
nanoFramework.Tools.BuildTasks/     Custom MSBuild tasks (resource gen, binary output, etc.)
```

## Tools

The `dotnet nano` umbrella CLI and the `nano-migrate` project migrator (with the companion
SDK-migration skill) live in the [nanoframework/nf-tools](https://github.com/nanoframework/nf-tools)
repository, under `tools/nano` and `tools/migrate`.

## Development

```bash
dotnet build
dotnet pack nanoFramework.NET.Sdk\nanoFramework.NET.Sdk.csproj
```

The resulting `.nupkg` can be tested locally by adding its output directory as a NuGet source.

### Release pipeline

Successful CI builds of eligible commits pushed to `main` automatically sign and publish
the SDK package to NuGet and Azure Artifacts, then create and publish a GitHub
release. Builds of pull requests, tags, other branches, and manually queued runs
do not publish. Existing path exclusions still determine which pushes trigger CI.
The version and prerelease status come from the package manifest.
The release-published workflow generates changelog notes while preserving text
outside its marked section.

Feed pushes cannot be rolled back. If a release fails partway through, inspect
both feeds, the signed `deployables` pipeline artifact, the tag and any draft
release before recovering manually. Existing package versions and tags must not
be overwritten or assumed to match. A failed changelog workflow can be rerun
from its GitHub Actions run. Alternatively, start the Generate Changelog workflow
manually with an existing release tag and, optionally, a previous tag or initial
commit as `from_tag`. Use the initial commit when regenerating the oldest release
after newer tags exist. Never use production feed credentials for tests.

### Smoke test

The `SmokeTest` project is a library, so its smoke test is to build it with the locally packed SDK and verify resource parity. From the repository root, run:

```powershell
.\test\SmokeTest\Run-SmokeTest.ps1 -Configuration Release
```

The runner packs the SDK into `test\SmokeTest\artifacts`, invokes `Create-NuGetConfig.ps1`, restores and builds the project, and runs `Verify-Parity.ps1`. It restores packages into a fresh isolated NuGet cache and verifies the cached SDK package hash matches the just-packed `.nupkg`. It temporarily updates the SDK pin and `NuGet.Config` for SDK resolution, then restores both checked-in files. Resource parity validation requires Visual Studio Build Tools.

The runner temporarily clears `NF_MDP_MSBUILDTASK_PATH` and `NF_MSBUILDTASK_PATH`
so the packaged tasks are used, and restores them afterward. The generated
`global.json` retains the smoke project's .NET SDK selection, or uses the
repository's selection when none is specified.

To qualify an unpublished MDP candidate, pass `-MdpPackageDirectory <feed>` and
`-MdpVersion <version>` to the runner. To also check rejection of an older Core
host, pass `-UnsupportedCoreMSBuild <path-to-older-SDK-MSBuild.dll>`.

`test\SmokeTestApp` is an executable referencing the resource library; it checks
string and binary resource values when run. Deployment and runtime validation
are not yet automated. The library's
`NanoSmokeCoreLibraryVersion` and `NanoSmokeResourceManagerVersion` properties
permit testing a compatible pair of package candidates; configure and verify the
corresponding package feed separately.

For VS deployment and debugging, `test\DeviceSmokeTest\DeviceSmokeTest.slnx`
contains a separate application and library, including generic type, string and
binary resource checks. It does not reference the native-method `SmokeTest`
fixture. Use this fixed solution location for repeatable IDE qualification.
The fixture defaults to published CoreLibrary `2.0.0-preview.137` and
ResourceManager `2.0.0-preview.19`. From the repository root, download the
published SDK version pinned by the solution into its local package source:

```powershell
$fixture = Join-Path $PWD 'test\DeviceSmokeTest'
$sdkVersion = (Get-Content (Join-Path $fixture 'global.json') -Raw |
    ConvertFrom-Json).'msbuild-sdks'.'nanoFramework.NET.Sdk'
$feed = Join-Path $fixture 'artifacts'
New-Item -ItemType Directory -Path $feed -Force | Out-Null
$package = "nanoframework.net.sdk.$sdkVersion.nupkg"
Invoke-WebRequest `
    -Uri "https://api.nuget.org/v3-flatcontainer/nanoframework.net.sdk/$sdkVersion/$package" `
    -OutFile (Join-Path $feed $package)
```

For an unpublished SDK candidate instead, pack it into the same local source:

```powershell
dotnet pack nanoFramework.NET.Sdk\nanoFramework.NET.Sdk.csproj -c Release `
    -o .\test\DeviceSmokeTest\artifacts
```

The solution's `global.json` pins the SDK package version, which must be present
in the local source even when it is published on NuGet.org. If the locally packed
SDK has a different version, update that pin before opening the solution. NuGet
uses the solution's `.packages` directory as its cache; a `NUGET_PACKAGES`
environment variable overrides that location. After repacking an SDK with the
same version, remove only that version's
`.packages\nanoframework.net.sdk\<version>` cache directory before reopening
the solution, so NuGet resolves the new package.
For packaged-task testing, start Visual Studio without `NF_MDP_MSBUILDTASK_PATH`
and `NF_MSBUILDTASK_PATH` set. These overrides can select local task builds
instead, including an older MetadataProcessor that silently omits resources.
After changing an override, rebuild the solution so existing PE files are
regenerated.
Open the solution in Visual Studio 2026, select `DeviceSmokeApp` as the startup
project, and deploy to a device with compatible CoreLibrary and ResourceManager
native contracts. The app prints
`DeviceSmokeApp: basic, generic and resource checks passed.` on success and throws
an exception if a check fails. Set a breakpoint in `Program.Main` to
exercise debugging. Override `NanoSmokeCoreLibraryVersion` and
`NanoSmokeResourceManagerVersion` if the device requires different compatible
packages. Image resources are not exercised by this device-independent fixture.

After building the library with an MDP that supports resource imports, check
both generated resource files in its PE with:

```powershell
.\test\SmokeTest\Verify-SmokePeResources.ps1 `
    -PePath .\test\SmokeTest\bin\Debug\netnano1.0\SmokeTest.pe `
    -ResourcePaths @(
        '.\test\SmokeTest\obj\Debug\netnano1.0\SmokeTest.Resources.nanoresources',
        '.\test\SmokeTest\obj\Debug\netnano1.0\SmokeTest.RuntimeChecks.nanoresources'
    )
```

To check that library DLLs remain untouched and executable bundles retain their
alignment, run against an extracted SDK package:

```powershell
.\test\SmokeTest\Test-BinaryOutput.ps1 -TasksDirectory C:\temp\sdk\tasks\net10.0
```

For Visual Studio MSBuild, use `tasks\net472` and supply `-MSBuildPath`.

To test native contract package metadata against a locally packed SDK, run
`.\test\SmokeTest\Test-PackageNativeContract.ps1 -PackageDirectory <feed>`.
Pass `-MSBuildPath <path>` to include Visual Studio MSBuild.

### Resource image backend

Both task frameworks use SkiaSharp 4.154.0 for BMP, GIF, and JPEG processing.
BMP output is tightly packed, top-down RGB565; byte-backed JPEG/GIF keep their
original encoded bytes. Framework Bitmap/Icon RESX objects retain their existing
serialization adapters. Other formats remain binary resources. The shared conversion
preserves the former modern-.NET quantization, intentionally replacing legacy
GDI+ dithering, padded-row copying, and JPEG/GIF re-encoding.
Decoded image buffers are limited to 256 MiB; larger images fail resource processing.

SkiaSharp is build-host tooling, not a device dependency. The SDK bundles its
MIT license and native third-party notices. Modern tasks include Windows
x86/x64/arm64, macOS universal, and Linux glibc/musl x64/arm64/arm native assets;
framework tasks include Windows x86/x64/arm64 assets. Asset inclusion is not a
claim that every architecture has been qualified. Linux.NoDependencies avoids
fontconfig but still requires a compatible OS/ABI.

To check native loading without involving MDP, extract the SDK package and run:

```powershell
dotnet msbuild test\SmokeTest\ResourceTasks.proj -p:SdkDirectory=C:\temp\sdk -p:OutputDirectory=C:\temp\resources
```

The same project runs under Visual Studio MSBuild and exercises the framework
tasks' separate AppDomains. CI runs the extracted-package check on Linux/macOS;
the Windows parity fixture includes odd-width BMP rows and encoded GIF/JPEG.

MDP remains responsible for importing precompiled resources into the final PE;
it does not need a SkiaSharp port. Check that boundary independently:

```powershell
.\test\SmokeTest\Verify-SmokePeResources.ps1 `
    -PePath test\SmokeTest\bin\Release\netnano1.0\SmokeTest.pe `
    -ResourcePaths @(
        'test\SmokeTest\obj\Release\netnano1.0\SmokeTest.Resources.nanoresources',
        'test\SmokeTest\obj\Release\netnano1.0\SmokeTest.RuntimeChecks.nanoresources'
    )
```

This verifier checks both resource files and their payloads in the little-endian
NFMRK2 smoke assembly. The SDK defaults to MDP `4.0.0-preview.146`, which includes
resource imports and disposal of resolver-owned dependency assemblies.
Legacy MDP/VS resource converters remain untouched.
Unset `NF_MDP_MSBUILDTASK_PATH` when qualifying the published MDP package;
otherwise a local developer override bypasses that package.

## License

See LICENSE file for details.
