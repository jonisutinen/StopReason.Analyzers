using System.Collections.Immutable;
using System.Composition;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace StopReason.Analyzers;

/// <summary>
/// Replaces <c>ToString()</c> with <c>Raw()</c>, which has the same type and returns the wire value. One rewrite is
/// right for ==, patterns, switches and string.Equals alike, which dropping the call is not: a pattern needs a string.
/// No fix when the text sits in a local, because the other uses of that local would change too.
/// </summary>
[ExportCodeFixProvider(LanguageNames.CSharp), Shared]
public sealed class QuotedComparisonCodeFixProvider : CodeFixProvider
{
    private const string Title = "Compare the raw value";

    public override ImmutableArray<string> FixableDiagnosticIds { get; } =
        ImmutableArray.Create(Descriptors.QuotedComparisonId);

    public override FixAllProvider GetFixAllProvider() => WellKnownFixAllProviders.BatchFixer;

    public override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        var root = await context.Document.GetSyntaxRootAsync(context.CancellationToken).ConfigureAwait(false);
        var model = await context.Document.GetSemanticModelAsync(context.CancellationToken).ConfigureAwait(false);
        if (root is null || model is null || AnthropicTypes.TryCreate(model.Compilation) is not { } types) return;

        foreach (var diagnostic in context.Diagnostics)
        {
            if (!diagnostic.Properties.ContainsKey(QuotedComparisonAnalyzer.InlineProperty)) continue;
            var node = root.FindNode(diagnostic.Location.SourceSpan, getInnermostNodeForTie: true);
            if (FindToString(node, model, types, context.CancellationToken) is not { } name) continue;

            context.RegisterCodeFix(
                CodeAction.Create(
                    Title,
                    _ => Task.FromResult(context.Document.WithSyntaxRoot(root.ReplaceNode(
                        name, SyntaxFactory.IdentifierName("Raw").WithTriviaFrom(name)))),
                    equivalenceKey: Title),
                diagnostic);
        }
    }

    private static SimpleNameSyntax? FindToString(
        SyntaxNode node, SemanticModel model, AnthropicTypes types, CancellationToken cancellationToken)
    {
        var names = node.DescendantNodesAndSelf().OfType<InvocationExpressionSyntax>()
            .Where(call => model.GetSymbolInfo(call, cancellationToken).Symbol is IMethodSymbol { Name: "ToString", Parameters.Length: 0 })
            .Select(call => call.Expression switch
            {
                MemberAccessExpressionSyntax member => (Name: (SimpleNameSyntax?)member.Name, Receiver: model.GetTypeInfo(member.Expression, cancellationToken).Type),
                MemberBindingExpressionSyntax binding => (Name: (SimpleNameSyntax?)binding.Name,
                    Receiver: binding.FirstAncestorOrSelf<ConditionalAccessExpressionSyntax>() is { } access
                        ? model.GetTypeInfo(access.Expression, cancellationToken).Type
                        : null),
                _ => (Name: null, Receiver: null),
            })
            .Where(found => found.Name is not null && types.IsStringApiEnum(found.Receiver))
            .Select(found => found.Name)
            .ToList();

        // Two candidates in one expression: no telling which one was reported, so leave it to a person.
        return names.Count == 1 ? names[0] : null;
    }
}
