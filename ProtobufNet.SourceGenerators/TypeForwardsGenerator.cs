using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;
using System.Threading;

namespace ProtobufNet.SourceGenerators;

/// <summary>
/// Adds a <c>[TypeForwardedTo]</c> for each type listed in an additional file
/// marked with <c>TypeForwards="true"</c> that one of the compilation's
/// references defines. Types the compilation defines or already forwards are
/// skipped, since forwarding them again is a compile error.
/// </summary>
[Generator(LanguageNames.CSharp)]
public sealed class TypeForwardsGenerator : IIncrementalGenerator
{
    private const string MetadataKey = "build_metadata.AdditionalFiles.TypeForwards";

    private static readonly DiagnosticDescriptor TypeNotFound = new(
        "PBNBS001",
        "Type cannot be forwarded",
        "'{0}' is not defined by this assembly or any of its references",
        "ProtobufNet.TypeForwards",
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor TypeAmbiguous = new(
        "PBNBS002",
        "Type is defined more than once",
        "'{0}' is defined by more than one reference ({1})",
        "ProtobufNet.TypeForwards",
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true);

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        IncrementalValueProvider<ImmutableArray<TypeList>> typeLists = context.AdditionalTextsProvider
            .Combine(context.AnalyzerConfigOptionsProvider)
            .Where(static pair => IsTypeList(pair.Right.GetOptions(pair.Left)))
            .Select(static (pair, cancellationToken) => ReadTypeList(pair.Left, cancellationToken))
            .Collect();

        // reduced to plain data so the output step stays cached across edits that don't affect it
        IncrementalValueProvider<ForwardsModel?> model = typeLists
            .Combine(context.CompilationProvider)
            .Select(static (pair, cancellationToken) => BuildModel(pair.Left, pair.Right, cancellationToken));

        context.RegisterSourceOutput(model, static (context, model) => Emit(context, model));
    }

    private static bool IsTypeList(AnalyzerConfigOptions options) =>
        options.TryGetValue(MetadataKey, out string? value) && string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);

    private static TypeList ReadTypeList(AdditionalText file, CancellationToken cancellationToken)
    {
        SourceText? text = file.GetText(cancellationToken);

        if (text == null)
        {
            // not [] - the System.Collections.Immutable Roslyn 4.3.1 ships with predates collection-expression support
            return new(file.Path, ImmutableArray<(string, Location)>.Empty);
        }

        ImmutableArray<(string, Location)>.Builder names = ImmutableArray.CreateBuilder<(string, Location)>();

        foreach (TextLine line in text.Lines)
        {
            string content = line.ToString();
            string name = content.Trim();

            if (name.Length == 0 || name.StartsWith("#", StringComparison.Ordinal))
            {
                continue;
            }

            int start = line.Start + content.IndexOf(name, StringComparison.Ordinal);
            TextSpan span = new(start, name.Length);
            names.Add((name, Location.Create(file.Path, span, text.Lines.GetLinePositionSpan(span))));
        }

        return new(file.Path, names.ToImmutable());
    }

    private static ForwardsModel? BuildModel(ImmutableArray<TypeList> typeLists, Compilation compilation, CancellationToken cancellationToken)
    {
        if (typeLists.IsEmpty)
        {
            return null;
        }

        IAssemblySymbol[] references = [.. compilation.References.Select(compilation.GetAssemblyOrModuleSymbol).OfType<IAssemblySymbol>()];

        HashSet<ITypeSymbol> alreadyForwarded = new(SymbolEqualityComparer.Default);

        foreach (AttributeData attribute in compilation.Assembly.GetAttributes())
        {
            if (attribute.AttributeClass?.ToDisplayString() == "System.Runtime.CompilerServices.TypeForwardedToAttribute" &&
                attribute.ConstructorArguments.Length == 1 &&
                attribute.ConstructorArguments[0].Value is INamedTypeSymbol forwarded)
            {
                alreadyForwarded.Add(forwarded.OriginalDefinition);
            }
        }

        ImmutableArray<string>.Builder forwards = ImmutableArray.CreateBuilder<string>();
        ImmutableArray<DiagnosticInfo>.Builder diagnostics = ImmutableArray.CreateBuilder<DiagnosticInfo>();
        HashSet<string> seen = new(StringComparer.Ordinal);

        foreach (TypeList typeList in typeLists)
        {
            foreach ((string name, Location location) in typeList.Names)
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (!seen.Add(name) || compilation.Assembly.GetTypeByMetadataName(name) != null)
                {
                    continue;
                }

                // a facade's forwarder is not a definition
                INamedTypeSymbol[] definitions =
                [
                    .. references
                        .Select(assembly => (Assembly: assembly, Type: assembly.GetTypeByMetadataName(name)))
                        .Where(r => r.Type != null && r.Type.DeclaredAccessibility == Accessibility.Public && SymbolEqualityComparer.Default.Equals(r.Type.ContainingAssembly, r.Assembly))
                        .Select(r => r.Type!)
                        .Distinct<INamedTypeSymbol>(SymbolEqualityComparer.Default),
                ];

                if (definitions.Length == 0)
                {
                    diagnostics.Add(new(TypeNotFound, location, name, null));
                    continue;
                }

                if (definitions.Length > 1)
                {
                    diagnostics.Add(new(TypeAmbiguous, location, name, string.Join(", ", definitions.Select(d => d.ContainingAssembly.Name))));
                    continue;
                }

                if (alreadyForwarded.Contains(definitions[0].OriginalDefinition))
                {
                    continue;
                }

                forwards.Add(name);
            }
        }

        return new(forwards.ToImmutable(), diagnostics.ToImmutable());
    }

    private static void Emit(SourceProductionContext context, ForwardsModel? model)
    {
        if (model == null)
        {
            return;
        }

        foreach (DiagnosticInfo diagnostic in model.Diagnostics)
        {
            context.ReportDiagnostic(Diagnostic.Create(diagnostic.Descriptor, diagnostic.Location, diagnostic.Name, diagnostic.Assemblies));
        }

        StringBuilder source = new();
        source.Append("// <auto-generated/> by ProtobufNet.SourceGenerators: types an earlier, merged protobuf-net.dll carried\r\n");

        foreach (string name in model.Forwards)
        {
            source.Append("[assembly: global::System.Runtime.CompilerServices.TypeForwardedTo(typeof(global::").Append(ToCSharp(name)).Append("))]\r\n");
        }

        context.AddSource("TypeForwards.g.cs", source.ToString());
    }

    // System.Memory`1 -> System.Memory<>
    private static string ToCSharp(string metadataName)
    {
        int tick = metadataName.LastIndexOf('`');

        if (tick < 0)
        {
            return metadataName;
        }

        return metadataName.Substring(0, tick) + "<" + new string(',', int.Parse(metadataName.Substring(tick + 1)) - 1) + ">";
    }

    // the locations are file locations (path and span), which compare by value and hold nothing of the compilation

    private sealed class TypeList(string path, ImmutableArray<(string Name, Location Location)> names) : IEquatable<TypeList>
    {
        public string Path { get; } = path;

        public ImmutableArray<(string Name, Location Location)> Names { get; } = names;

        // locations included, so a diagnostic never points at a line that has since moved
        public bool Equals(TypeList? other) => other != null && Path == other.Path && Names.SequenceEqual(other.Names);

        public override bool Equals(object? obj) => Equals(obj as TypeList);

        public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Path);
    }

    private sealed class ForwardsModel(ImmutableArray<string> forwards, ImmutableArray<DiagnosticInfo> diagnostics) : IEquatable<ForwardsModel>
    {
        public ImmutableArray<string> Forwards { get; } = forwards;

        public ImmutableArray<DiagnosticInfo> Diagnostics { get; } = diagnostics;

        public bool Equals(ForwardsModel? other) => other != null && Forwards.SequenceEqual(other.Forwards) && Diagnostics.SequenceEqual(other.Diagnostics);

        public override bool Equals(object? obj) => Equals(obj as ForwardsModel);

        public override int GetHashCode() => Forwards.Length;
    }

    private readonly struct DiagnosticInfo(DiagnosticDescriptor descriptor, Location location, string name, string? assemblies) : IEquatable<DiagnosticInfo>
    {
        public DiagnosticDescriptor Descriptor { get; } = descriptor;

        public Location Location { get; } = location;

        public string Name { get; } = name;

        public string? Assemblies { get; } = assemblies;

        public bool Equals(DiagnosticInfo other) =>
            Descriptor.Equals(other.Descriptor) && Location.Equals(other.Location) && Name == other.Name && Assemblies == other.Assemblies;

        public override bool Equals(object? obj) => obj is DiagnosticInfo other && Equals(other);

        public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Name);
    }
}
