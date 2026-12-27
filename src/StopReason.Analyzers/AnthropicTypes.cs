using System;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;

namespace StopReason.Analyzers;

/// <summary>
/// The SDK types the rules care about, resolved from the compilation. Everything is matched by symbol, never by
/// name alone: plenty of code bases have their own <c>Message</c> with a <c>StopReason</c> on it.
/// </summary>
internal sealed class AnthropicTypes
{
    private readonly INamedTypeSymbol _apiEnum;
    private readonly ImmutableArray<INamedTypeSymbol> _messages;
    private readonly ImmutableArray<INamedTypeSymbol> _structuredMessages;
    private readonly ImmutableArray<INamedTypeSymbol> _jsonFormats;

    private AnthropicTypes(
        INamedTypeSymbol apiEnum,
        ImmutableArray<INamedTypeSymbol> messages,
        ImmutableArray<INamedTypeSymbol> structuredMessages,
        ImmutableArray<INamedTypeSymbol> jsonFormats)
    {
        _apiEnum = apiEnum;
        _messages = messages;
        _structuredMessages = structuredMessages;
        _jsonFormats = jsonFormats;
    }

    /// <summary>Null when the compilation does not reference the official SDK, so other projects pay nothing.</summary>
    public static AnthropicTypes? TryCreate(Compilation compilation)
    {
        if (compilation.GetTypeByMetadataName("Anthropic.Core.ApiEnum`2") is not { } apiEnum) return null;
        return new AnthropicTypes(
            apiEnum,
            Resolve("Anthropic.Models.Messages.Message", "Anthropic.Models.Beta.Messages.BetaMessage"),
            Resolve("Anthropic.Helpers.StructuredMessage`1", "Anthropic.Helpers.BetaStructuredMessage`1"),
            Resolve("Anthropic.Models.Messages.JsonOutputFormat", "Anthropic.Models.Beta.Messages.BetaJsonOutputFormat"));

        ImmutableArray<INamedTypeSymbol> Resolve(params string[] names) =>
            names.Select(compilation.GetTypeByMetadataName).OfType<INamedTypeSymbol>().ToImmutableArray();
    }

    /// <summary>An <c>ApiEnum&lt;string, T&gt;</c>: the wrapper the SDK puts around every open string enum.</summary>
    public bool IsStringApiEnum(ITypeSymbol? type) =>
        type is INamedTypeSymbol { TypeArguments.Length: 2 } named
        && Same(named.OriginalDefinition, _apiEnum)
        && named.TypeArguments[0].SpecialType == SpecialType.System_String;

    public bool IsMessage(ITypeSymbol? type) => IsOneOf(type, _messages) || IsStructuredMessage(type);

    public bool IsStructuredMessage(ITypeSymbol? type) => IsOneOf(type, _structuredMessages);

    public bool IsJsonFormat(ITypeSymbol? type) => IsOneOf(type, _jsonFormats);

    public static bool IsSdkMethod(IMethodSymbol method) =>
        method.ContainingAssembly?.Name is { } name
        && (name == "Anthropic" || name.StartsWith("Anthropic.", StringComparison.Ordinal));

    private static bool IsOneOf(ITypeSymbol? type, ImmutableArray<INamedTypeSymbol> candidates) =>
        type is not null && candidates.Any(c => Same(type.OriginalDefinition, c));

    private static bool Same(ISymbol a, ISymbol b) => SymbolEqualityComparer.Default.Equals(a, b);
}
