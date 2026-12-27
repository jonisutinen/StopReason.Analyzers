using Microsoft.CodeAnalysis;

namespace StopReason.Analyzers;

public static class Descriptors
{
    public const string QuotedComparisonId = "SRA001";
    public const string UncheckedContentId = "SRA002";
    public const string DenyListId = "SRA003";

    private const string Category = "Reliability";

    public static readonly DiagnosticDescriptor QuotedComparison = new(
        QuotedComparisonId,
        "ApiEnum.ToString() compared with a plain string never matches",
        "This never matches \"{0}\": ApiEnum.ToString() returns the JSON text, quotes included. Compare the value itself with ==, or call Raw().",
        Category,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "The Anthropic C# SDK wraps string enums in ApiEnum<string, T>. Its ToString() returns the JSON form, "
            + "so max_tokens comes back with quotation marks around it. A comparison with the bare word compiles, runs and is always false.");

    public static readonly DiagnosticDescriptor UncheckedContent = new(
        UncheckedContentId,
        "Message content read without looking at StopReason",
        "The content of '{0}' is read, but its StopReason never is: a cut-off or refused answer looks like a finished one",
        Category,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "max_tokens, refusal and schema_enforcement_failed all arrive as HTTP 200. StopReason is the only thing "
            + "that tells them apart from a complete answer.");

    public static readonly DiagnosticDescriptor DenyList = new(
        DenyListId,
        "Structured output guarded by a deny-list of stop reasons",
        "Structured output is accepted for every stop reason except the ones listed here: require end_turn instead, so that an unlisted reason is rejected too",
        Category,
        DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        description: "Anthropic's guidance is to parse JSON output only when stop_reason is end_turn. A list of known bad "
            + "reasons lets model_context_window_exceeded, schema_enforcement_failed and any later addition through.");
}
