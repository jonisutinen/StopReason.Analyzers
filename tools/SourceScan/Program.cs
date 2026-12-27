using System;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using StopReason.Analyzers;

// Runs the rules over loose .cs files without building, restoring or executing anything that belongs to them, which
// is the only sane way to look at a stranger's code. Every file is compiled alone, so types from the rest of its
// project are missing. The SDK types resolve, and those are what the rules look at, but a client hidden behind a
// project's own type does not: the finding count is a lower bound.
if (args.Length == 0)
{
    Console.Error.WriteLine("usage: SourceScan <file or directory> ...");
    return 2;
}

var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
    .Split(Path.PathSeparator)
    .Select(path => MetadataReference.CreateFromFile(path))
    .ToImmutableArray();
ImmutableArray<DiagnosticAnalyzer> analyzers = [new QuotedComparisonAnalyzer(), new StopReasonFlowAnalyzer()];
var implicitUsings = CSharpSyntaxTree.ParseText(
    "global using System; global using System.Collections.Generic; global using System.IO; global using System.Linq; "
    + "global using System.Net.Http; global using System.Threading; global using System.Threading.Tasks;");

var files = args.SelectMany(a => Directory.Exists(a)
    ? Directory.EnumerateFiles(a, "*.cs", SearchOption.AllDirectories)
    : [a]).Order(StringComparer.Ordinal).ToList();
int withResponse = 0, findings = 0;

foreach (var file in files)
{
    var tree = CSharpSyntaxTree.ParseText(File.ReadAllText(file), path: file);
    var compilation = CSharpCompilation.Create("scan", [implicitUsings, tree], references,
        new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

    // A file in which no expression has a response type says nothing about the rules, so it must not count as clean.
    var model = compilation.GetSemanticModel(tree);
    if (!tree.GetRoot().DescendantNodes().Any(node => model.GetTypeInfo(node).Type is
        {
            ContainingAssembly.Name: "Anthropic",
            Name: "Message" or "BetaMessage" or "StructuredMessage" or "BetaStructuredMessage",
        })) continue;
    withResponse++;

    foreach (var diagnostic in await compilation.WithAnalyzers(analyzers).GetAnalyzerDiagnosticsAsync())
    {
        findings++;
        Console.WriteLine($"{diagnostic.Id}  {file}:{diagnostic.Location.GetLineSpan().StartLinePosition.Line + 1}");
    }
}

Console.WriteLine($"{files.Count} files, {withResponse} handle a response, {findings} findings");
return 0;
