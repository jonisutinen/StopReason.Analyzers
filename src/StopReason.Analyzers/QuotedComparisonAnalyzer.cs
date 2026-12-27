using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace StopReason.Analyzers;

/// <summary>SRA001: <c>message.StopReason?.ToString() == "max_tokens"</c> and its relatives.</summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class QuotedComparisonAnalyzer : DiagnosticAnalyzer
{
    /// <summary>Present when the ToString() call sits inside the reported expression, so that a fix can be offered.</summary>
    public const string InlineProperty = "Inline";

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
        ImmutableArray.Create(Descriptors.QuotedComparison);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            if (AnthropicTypes.TryCreate(start.Compilation) is not { } types) return;
            start.RegisterOperationAction(c => Analyze(c, types),
                OperationKind.Binary, OperationKind.Invocation, OperationKind.IsPattern,
                OperationKind.Switch, OperationKind.SwitchExpression);
        });
    }

    private static void Analyze(OperationAnalysisContext context, AnthropicTypes types)
    {
        switch (context.Operation)
        {
            case IBinaryOperation { OperatorKind: BinaryOperatorKind.Equals or BinaryOperatorKind.NotEquals } binary:
                Check(binary.LeftOperand, new[] { binary.RightOperand }, binary);
                Check(binary.RightOperand, new[] { binary.LeftOperand }, binary);
                break;

            case IInvocationOperation { TargetMethod: { Name: "Equals", ContainingType.SpecialType: SpecialType.System_String } } call:
                var operands = new List<IOperation>();
                if (call.Instance is { } instance) operands.Add(instance);
                // The StringComparison argument is an enum constant and drops out as a non-string.
                operands.AddRange(call.Arguments.Select(a => a.Value));
                if (operands.Count < 2) break;
                Check(operands[0], new[] { operands[1] }, call);
                Check(operands[1], new[] { operands[0] }, call);
                break;

            case IIsPatternOperation isPattern:
                var constants = new List<IOperation>();
                OperationHelpers.TryGetPatternConstants(isPattern.Pattern, constants);
                Check(isPattern.Value, constants, isPattern);
                break;

            case ISwitchOperation statement:
                Check(statement.Value, OperationHelpers.SwitchConstants(statement).Constants, statement.Value);
                break;

            case ISwitchExpressionOperation expression:
                Check(expression.Value, OperationHelpers.SwitchConstants(expression).Constants, expression.Value);
                break;
        }

        void Check(IOperation value, IReadOnlyList<IOperation> comparedWith, IOperation reportAt)
        {
            // Constants first: it is the cheap test and rules out nearly every operation in a code base.
            var words = comparedWith.Select(PlainWord).OfType<string>().ToList();
            if (words.Count == 0) return;
            if (Trace(value, types, followLocal: true) is not { } traced) return;

            // `x.ToString() ?? "none"` really can equal "none".
            var word = words.FirstOrDefault(w => !traced.Fallbacks.Contains(w));
            if (word is null) return;

            var properties = traced.Inline
                ? ImmutableDictionary<string, string?>.Empty.Add(InlineProperty, "true")
                : ImmutableDictionary<string, string?>.Empty;
            context.ReportDiagnostic(Diagnostic.Create(
                Descriptors.QuotedComparison, reportAt.Syntax.GetLocation(), properties, word));
        }
    }

    /// <summary>
    /// A constant that JSON text can never equal. Someone who writes <c>"\"max_tokens\""</c> knows about the quotes,
    /// and an empty string is how people test for "no value".
    /// </summary>
    private static string? PlainWord(IOperation operation) =>
        operation.ConstantValue is { HasValue: true, Value: string { Length: > 0 } text } && text[0] != '"' ? text : null;

    private sealed class Traced
    {
        public Traced(bool inline, ImmutableHashSet<string> fallbacks)
        {
            Inline = inline;
            Fallbacks = fallbacks;
        }

        public bool Inline { get; }
        public ImmutableHashSet<string> Fallbacks { get; }
    }

    /// <summary>Follows a value back to <c>ApiEnum.ToString()</c>, through <c>?.</c>, <c>??</c> and one local.</summary>
    private static Traced? Trace(IOperation operation, AnthropicTypes types, bool followLocal)
    {
        operation = OperationHelpers.Unwrap(operation);
        switch (operation)
        {
            case IConditionalAccessOperation conditional:
                return Trace(conditional.WhenNotNull, types, followLocal);

            case IInvocationOperation { TargetMethod: { Name: "ToString", Parameters.Length: 0 }, Instance: { } instance }
                when types.IsStringApiEnum(instance.Type):
                return new Traced(inline: true, ImmutableHashSet<string>.Empty);

            case ICoalesceOperation coalesce when Trace(coalesce.Value, types, followLocal) is { } left:
                // A fallback that is not a constant could be anything, including the word compared with.
                return coalesce.WhenNull is IThrowOperation or IConversionOperation { Operand: IThrowOperation } ? left
                    : coalesce.WhenNull.ConstantValue is { HasValue: true, Value: var fallback }
                        ? new Traced(left.Inline, fallback is string text ? left.Fallbacks.Add(text) : left.Fallbacks)
                        : null;

            case ILocalReferenceOperation reference when followLocal:
                return OperationHelpers.AssignedValues(reference.Local, OperationHelpers.Root(reference)) is { Count: 1 } values
                    && Trace(values[0], types, followLocal: false) is { } source
                        ? new Traced(inline: false, source.Fallbacks)
                        : null;

            default:
                return null;
        }
    }
}
