using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace StopReason.Analyzers;

internal static class OperationHelpers
{
    /// <summary>Strips conversions and parentheses, which never change what is being compared here.</summary>
    public static IOperation Unwrap(IOperation operation)
    {
        while (true)
        {
            switch (operation)
            {
                case IConversionOperation conversion: operation = conversion.Operand; break;
                case IParenthesizedOperation parenthesized: operation = parenthesized.Operand; break;
                default: return operation;
            }
        }
    }

    public static IOperation Root(IOperation operation)
    {
        while (operation.Parent is { } parent) operation = parent;
        return operation;
    }

    /// <summary>
    /// Every value written to a local in the block, or null when something other than a plain assignment can write it
    /// (out/ref, deconstruction, a foreach or pattern variable). Null means "do not reason about this local".
    /// </summary>
    public static IReadOnlyList<IOperation>? AssignedValues(ILocalSymbol local, IOperation root)
    {
        var values = new List<IOperation>();
        var declared = false;
        foreach (var operation in root.DescendantsAndSelf())
        {
            switch (operation)
            {
                case IVariableDeclaratorOperation declarator when Same(declarator.Symbol, local):
                    declared = true;
                    if (declarator.GetVariableInitializer() is { } initializer) values.Add(initializer.Value);
                    break;
                case ILocalReferenceOperation reference when Same(reference.Local, local):
                    switch (reference.Parent)
                    {
                        case ISimpleAssignmentOperation assignment when assignment.Target == reference:
                            values.Add(assignment.Value);
                            break;
                        case IAssignmentOperation other when other.Target == reference:
                        case IArgumentOperation { Parameter.RefKind: RefKind.Ref or RefKind.Out }:
                        case ITupleOperation { Parent: IDeconstructionAssignmentOperation }:
                        case IAddressOfOperation:
                            return null;
                    }

                    break;
            }
        }

        return declared ? values : null;
    }

    /// <summary>The constants a pattern compares with. False when the pattern contains anything else.</summary>
    public static bool TryGetPatternConstants(IPatternOperation pattern, ICollection<IOperation> constants)
    {
        switch (pattern)
        {
            case IConstantPatternOperation constant:
                constants.Add(constant.Value);
                return true;
            case INegatedPatternOperation negated:
                return TryGetPatternConstants(negated.Pattern, constants);
            case IBinaryPatternOperation binary:
                // Not short-circuited: SRA001 wants every constant even when one side is something else.
                return TryGetPatternConstants(binary.LeftPattern, constants)
                    & TryGetPatternConstants(binary.RightPattern, constants);
            default:
                return false;
        }
    }

    /// <summary>The constants a switch selects on, and whether it has an arm for everything else.</summary>
    public static (ImmutableArray<IOperation> Constants, bool HasDefault) SwitchConstants(IOperation operation)
    {
        var constants = new List<IOperation>();
        var hasDefault = false;
        if (operation is ISwitchOperation statement)
        {
            foreach (var clause in statement.Cases.SelectMany(c => c.Clauses))
            {
                switch (clause)
                {
                    case ISingleValueCaseClauseOperation single: constants.Add(single.Value); break;
                    case IPatternCaseClauseOperation pattern: hasDefault |= !TryGetPatternConstants(pattern.Pattern, constants); break;
                    default: hasDefault = true; break;
                }
            }
        }
        else if (operation is ISwitchExpressionOperation expression)
        {
            foreach (var arm in expression.Arms) hasDefault |= !TryGetPatternConstants(arm.Pattern, constants);
        }

        return (constants.ToImmutableArray(), hasDefault);
    }

    public static bool Same(ISymbol a, ISymbol b) => SymbolEqualityComparer.Default.Equals(a, b);
}
