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

The SDK's modern build tasks require an MSBuild host running .NET 10 or later;
installing the runtime alone does not upgrade an older `dotnet` SDK's MSBuild.
Framework MSBuild uses the separate `net472` task payload. The SDK's source build
uses the .NET 10.0.4xx SDK. Visual Studio 2022 supports the 10.0.1xx SDK only
with the limitations in Microsoft's [SDK and Visual Studio compatibility matrix](https://learn.microsoft.com/en-us/dotnet/core/porting/versioning-sdk-msbuild-vs);
10.0.4xx requires Visual Studio 2026/MSBuild 18 or later. This does not change
the extension's legacy project support.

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

### Smoke test

The `SmokeTest` project is a library, so its smoke test is to build it with the locally packed SDK and verify resource parity. From the repository root, run:

```powershell
.\test\SmokeTest\Run-SmokeTest.ps1 -Configuration Release
```

The runner packs the SDK into `test\SmokeTest\artifacts`, invokes `Create-NuGetConfig.ps1`, restores and builds the project, and runs `Verify-Parity.ps1`. It restores packages into a fresh isolated NuGet cache and verifies the cached SDK package hash matches the just-packed `.nupkg`. It temporarily updates the SDK pin and `NuGet.Config` for SDK resolution, then restores both checked-in files. Resource parity validation requires Visual Studio Build Tools.

To qualify an unpublished MDP candidate, pass `-MdpPackageDirectory <feed>` and
`-MdpVersion <version>` to the runner. To also check rejection of an older Core
host, pass `-UnsupportedCoreMSBuild <path-to-older-SDK-MSBuild.dll>`.

## License

See LICENSE file for details.
