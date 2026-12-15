# protobuf-net for Beat Saber
[![GitHub Actions Workflow Status](https://img.shields.io/github/actions/workflow/status/nicoco007/BeatSaber-protobuf-net/build.yml?style=flat-square)](https://github.com/nicoco007/BeatSaber-protobuf-net/actions/workflows/build.yml)
[![Latest Release](https://img.shields.io/github/v/release/nicoco007/BeatSaber-protobuf-net?style=flat-square)](https://github.com/nicoco007/BeatSaber-protobuf-net/releases)

Compiles an unmodified release of [protobuf-net](https://github.com/protobuf-net/protobuf-net) against Beat Saber's own managed assemblies.

## How it works
Each project here is an ordinary project that compiles upstream's sources itself:

- [`protobuf-net.Core/protobuf-net.Core.csproj`](protobuf-net.Core/protobuf-net.Core.csproj) compiles upstream's `src/protobuf-net.Core`.
- [`protobuf-net/protobuf-net.csproj`](protobuf-net/protobuf-net.csproj) compiles `src/protobuf-net`, references Core, and owns the manifest and artifact, which carry both DLLs.

Both download & reference their respective upstream project. Nothing in the protobuf-net sources is changed.

## Building
Create `Common.props.user` in the repository root, pointing at your game install (it applies to both projects):
```xml
<?xml version="1.0" encoding="utf-8"?>
<Project>
  <PropertyGroup>
    <BeatSaberDir>C:\Program Files (x86)\Steam\steamapps\common\Beat Saber</BeatSaberDir>
  </PropertyGroup>
</Project>
```

## Releasing a new version
1. Set `<Version>` in `Common.props` to the upstream protobuf-net tag (e.g. `3.4.40`), and update `<GameVersion>` in `protobuf-net/protobuf-net.csproj` if needed.
2. Commit, then push a tag `v<Version>` (e.g. `v3.4.40`).

## Compatibility with the previous, merged protobuf-net.dll

The first version of protobuf-net.dll distributed for modding had all its dependencies merged into it. [`MergedTypes.txt`](protobuf-net/MergedTypes.txt) lists every public type that DLL defined. It is generated from that DLL with Tools/Get-PublicTypes.ps1:

```powershell
./Tools/Get-PublicTypes.ps1 path/to/protobuf-net.dll -OutputFile protobuf-net/MergedTypes.txt
```

The build gives the new protobuf-net.dll a [TypeForwardedTo] for each one it does not define itself. The type forwarders are written by a source generator, `TypeForwardsGenerator` in [`ProtobufNet.SourceGenerators`](ProtobufNet.SourceGenerators), which forwards each type in [`MergedTypes.txt`](protobuf-net/MergedTypes.txt) to whichever reference defines it (whether it be protobuf-net.Core or game assemblies).

This allows existing mods compiled against the merged protobuf-net.dll to continue working with the new protobuf-net.dll, but compiling against the new protobuf-net.dll will require referencing protobuf-net.Core and any other assemblies that define the types you use.
