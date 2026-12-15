# protobuf-net for Beat Saber Source Generators
Source generators used to build protobuf-net against Beat Saber's managed assemblies. Reference this project as an analyzer:

```xml
<ProjectReference Include="..\ProtobufNet.SourceGenerators\ProtobufNet.SourceGenerators.csproj" OutputItemType="Analyzer" ReferenceOutputAssembly="false" />
```

## TypeForwardsGenerator
Adds a `[TypeForwardedTo]` for each type listed in an additional file marked with `TypeForwards="true"`, pointing at whichever of the compilation's references defines it. Types the compilation defines or already forwards are skipped.

```xml
<ItemGroup>
  <CompilerVisibleItemMetadata Include="AdditionalFiles" MetadataName="TypeForwards" />
  <AdditionalFiles Include="MergedTypes.txt" TypeForwards="true" />
</ItemGroup>
```

The file lists one full metadata name (e.g. ``System.Memory`1``) per line; `#` starts a comment. The assembly that defines a type has to be referenced for it to be forwarded.

| ID | Severity | Meaning |
| --- | --- | --- |
| `PBNBS001` | Warning | No reference defines the type, so it is not forwarded. |
| `PBNBS002` | Warning | More than one reference defines the type, so it is not forwarded. |
