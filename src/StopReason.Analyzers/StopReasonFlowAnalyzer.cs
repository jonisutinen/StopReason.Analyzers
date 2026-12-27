using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace StopReason.Analyzers;

/// <summary>
/// SRA002 and SRA003. Both look at one method body at a time and only at messages that body got from the SDK itself.
/// As soon as the message, or its stop reason, is handed to other code the rules stay quiet: the check may be there,
/// and a rule that guesses wrong gets switched off.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class StopReasonFlowAnalyzer : DiagnosticAnalyzer
{
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
        ImmutableArray.Create(Descriptors.UncheckedContent, Descriptors.DenyList);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            if (AnthropicTypes.TryCreate(start.Compilation) is not { } types) return;

            // Per type, because the request with its schema is often built in a method of its own.
            start.RegisterSymbolStartAction(symbol =>
            {
                var asksForJson = 0;
                var denyLists = new ConcurrentBag<(Location Location, bool Structured)>();

                symbol.RegisterOperationAction(c =>
                {
                    if (types.IsJsonFormat(c.Operation.Type)) System.Threading.Interlocked.Exchange(ref asksForJson, 1);
                }, OperationKind.ObjectCreation);

                symbol.RegisterOperationBlockAction(c =>
                {
                    foreach (var block in c.OperationBlocks) AnalyzeBlock(c, block, types, denyLists);
                });

                symbol.RegisterSymbolEndAction(c =>
                {
                    foreach (var (location, structured) in denyLists)
                    {
                        if (structured || asksForJson == 1)
                            c.ReportDiagnostic(Diagnostic.Create(Descriptors.DenyList, location));
                    }
                });
            }, SymbolKind.NamedType);
        });
    }

    private static void AnalyzeBlock(
        OperationBlockAnalysisContext context,
        IOperation block,
        AnthropicTypes types,
        ConcurrentBag<(Location, bool)> denyLists)
    {
        var locals = new Dictionary<ILocalSymbol, List<ILocalReferenceOperation>>(SymbolEqualityComparer.Default);
        foreach (var operation in block.DescendantsAndSelf())
        {
            switch (operation)
            {
                case ILocalReferenceOperation reference when types.IsMessage(reference.Type):
                    if (!locals.TryGetValue(reference.Local, out var references))
                        locals.Add(reference.Local, references = new List<ILocalReferenceOperation>());
                    references.Add(reference);
                    break;

                // (await client.Messages.Create(...)).Content: nobody else can see the stop reason.
                case IPropertyReferenceOperation { Property.Name: "Content", Instance: { } instance } property
                    when types.IsMessage(instance.Type) && IsSdkCall(instance):
                    context.ReportDiagnostic(Diagnostic.Create(
                        Descriptors.UncheckedContent, property.Syntax.GetLocation(), "the response"));
                    break;
            }
        }

        foreach (var pair in locals)
        {
            var local = pair.Key;
            if (OperationHelpers.AssignedValues(local, block) is not { } values) continue;
            var sources = values.Where(v => !IsNull(v)).ToList();
            if (sources.Count == 0 || !sources.All(IsSdkCall)) continue;

            if (!TryCollectUses(pair.Value, out var content, out var stopReasons) || content.Count == 0) continue;

            if (stopReasons.Count == 0)
            {
                var first = content.OrderBy(c => c.Syntax.SpanStart).First();
                context.ReportDiagnostic(Diagnostic.Create(
                    Descriptors.UncheckedContent, first.Syntax.GetLocation(), local.Name));
            }
            else if (FindDenyList(stopReasons, block) is { } comparison)
            {
                denyLists.Add((comparison.Syntax.GetLocation(), types.IsStructuredMessage(local.Type)));
            }
        }
    }

    /// <summary>A call into the SDK, seen through await, ConfigureAwait and the blocking equivalents.</summary>
    private static bool IsSdkCall(IOperation operation)
    {
        while (true)
        {
            operation = OperationHelpers.Unwrap(operation);
            switch (operation)
            {
                case IAwaitOperation awaited:
                    operation = awaited.Operation;
                    break;
                case IPropertyReferenceOperation { Property.Name: "Result", Instance: { } task }:
                    operation = task;
                    break;
                case IInvocationOperation { TargetMethod.Name: "ConfigureAwait" or "GetAwaiter" or "GetResult" or "WaitAsync", Instance: { } inner }:
                    operation = inner;
                    break;
                case IInvocationOperation call:
                    return AnthropicTypes.IsSdkMethod(call.TargetMethod);
                default:
                    return false;
            }
        }
    }

    private static bool IsNull(IOperation operation) =>
        OperationHelpers.Unwrap(operation) is IDefaultValueOperation or { ConstantValue: { HasValue: true, Value: null } };

    /// <summary>Sorts the uses of a message into content reads and stop reason reads. False when the message leaves the method.</summary>
    private static bool TryCollectUses(
        IEnumerable<ILocalReferenceOperation> references,
        out List<IOperation> content,
        out List<IOperation> stopReasons)
    {
        content = new List<IOperation>();
        stopReasons = new List<IOperation>();
        foreach (var reference in references)
        {
            switch (reference.Parent)
            {
                case ISimpleAssignmentOperation assignment when assignment.Target == reference:
                    break;
                case IPropertyReferenceOperation property:
                    Add(property, content, stopReasons);
                    break;
                case IConditionalAccessOperation conditional when conditional.Operation == reference:
                    var member = conditional.WhenNotNull.DescendantsAndSelf()
                        .OfType<IPropertyReferenceOperation>()
                        .FirstOrDefault(p => p.Instance is IConditionalAccessInstanceOperation
                            && SymbolEqualityComparer.Default.Equals(p.Instance.Type, reference.Type));
                    if (member is null) return false;
                    Add(member, content, stopReasons);
                    break;
                case IBinaryOperation binary when IsNull(binary.LeftOperand) || IsNull(binary.RightOperand):
                case IConversionOperation { Parent: IBinaryOperation wide } when IsNull(wide.LeftOperand) || IsNull(wide.RightOperand):
                    break;
                case IIsPatternOperation isPattern when OnlyNull(isPattern.Pattern):
                    break;
                default:
                    return false;
            }
        }

        return true;

        static void Add(IPropertyReferenceOperation property, List<IOperation> content, List<IOperation> stopReasons)
        {
            if (property.Property.Name == "Content") content.Add(property);
            else if (property.Property.Name == "StopReason") stopReasons.Add(property);
        }
    }

    private static bool OnlyNull(IPatternOperation pattern)
    {
        var constants = new List<IOperation>();
        return OperationHelpers.TryGetPatternConstants(pattern, constants) && constants.All(IsNull);
    }

    /// <summary>
    /// The first comparison, when every use of the stop reason is a comparison with a named reason and none of them is
    /// end_turn. Any other use (passed on, returned, a switch with a default arm) may be a proper check, so: null.
    /// </summary>
    private static IOperation? FindDenyList(IEnumerable<IOperation> stopReasons, IOperation block)
    {
        IOperation? first = null;
        var pending = new Queue<(IOperation Use, bool FollowLocal)>(stopReasons.Select(s => (s, true)));
        while (pending.Count > 0)
        {
            var (use, followLocal) = pending.Dequeue();
            var value = Widen(use);
            var constants = new List<IOperation>();
            switch (value.Parent)
            {
                // Printed, or boxed into a log call: neither is a check.
                case IInterpolationOperation:
                case IArgumentOperation or IArrayInitializerOperation when value.Type?.SpecialType == SpecialType.System_Object:
                    continue;
                case IBinaryOperation { OperatorKind: BinaryOperatorKind.Equals or BinaryOperatorKind.NotEquals } binary:
                    constants.Add(binary.LeftOperand == value ? binary.RightOperand : binary.LeftOperand);
                    break;
                case IIsPatternOperation isPattern when isPattern.Value == value:
                    if (!OperationHelpers.TryGetPatternConstants(isPattern.Pattern, constants)) return null;
                    break;
                case ISwitchOperation or ISwitchExpressionOperation:
                    var (cases, hasDefault) = OperationHelpers.SwitchConstants(value.Parent);
                    if (hasDefault) return null;
                    constants.AddRange(cases);
                    break;
                case IVariableInitializerOperation { Parent: IVariableDeclaratorOperation declarator } when followLocal:
                    if (OperationHelpers.AssignedValues(declarator.Symbol, block) is not { Count: 1 }) return null;
                    foreach (var reference in block.DescendantsAndSelf().OfType<ILocalReferenceOperation>())
                    {
                        if (OperationHelpers.Same(reference.Local, declarator.Symbol)) pending.Enqueue((reference, false));
                    }

                    continue;
                default:
                    return null;
            }

            foreach (var constant in constants)
            {
                if (IsNull(constant)) continue;
                if (ReasonName(constant) is not { } name || name is "end_turn" or "EndTurn" or "schema_enforcement_failed") return null;
                if (first is null || value.Parent.Syntax.SpanStart < first.Syntax.SpanStart) first = value.Parent;
            }
        }

        return first;
    }

    /// <summary>Climbs from <c>StopReason</c> to the whole operand: <c>message.StopReason?.Raw()</c>, conversions included.</summary>
    private static IOperation Widen(IOperation operation)
    {
        while (true)
        {
            switch (operation.Parent)
            {
                case IConversionOperation or IParenthesizedOperation:
                case IInvocationOperation { TargetMethod.Name: "Raw" or "Value", Arguments.Length: 0 }:
                case IConditionalAccessOperation conditional when conditional.WhenNotNull == operation || EndsInValue(conditional.WhenNotNull):
                    operation = operation.Parent;
                    break;
                default:
                    return operation;
            }
        }
    }

    /// <summary>The right-hand side of <c>StopReason?.Raw()</c>. Anything longer (ToString, Length) is not the reason itself.</summary>
    private static bool EndsInValue(IOperation whenNotNull) =>
        OperationHelpers.Unwrap(whenNotNull) is IInvocationOperation
        {
            TargetMethod.Name: "Raw" or "Value",
            Instance: IConditionalAccessInstanceOperation,
        };

    private static string? ReasonName(IOperation constant) =>
        OperationHelpers.Unwrap(constant) switch
        {
            IFieldReferenceOperation { Field.ContainingType.TypeKind: TypeKind.Enum } field => field.Field.Name,
            { ConstantValue: { HasValue: true, Value: string text } } => text,
            _ => null,
        };
}
