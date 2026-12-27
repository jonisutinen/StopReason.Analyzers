using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp.Testing;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Testing;

namespace StopReason.Analyzers.Tests;

/// <summary>
/// Compiles the snippets against the real Anthropic package, once per supported version. A stub of the SDK would
/// prove that the rules match the stub.
/// </summary>
internal static class Verify
{
    public static readonly string[] SdkVersions = ["13.12.0", "13.17.0"];

    // The testing library has no net10.0 preset, and the SDK needs the System.Text.Json of .NET 10.
    private static readonly ReferenceAssemblies Net10 = new(
        "net10.0", new PackageIdentity("Microsoft.NETCore.App.Ref", "10.0.0"), Path.Combine("ref", "net10.0"));

    private const string Prelude = """
        using System;
        using System.Collections.Generic;
        using System.Linq;
        using System.Text.Json;
        using System.Threading.Tasks;
        using Anthropic;
        using Anthropic.Models.Messages;
        using Anthropic.Services;

        """;

    /// <summary>Wraps statements in a method that has a client, request parameters and a place to put text.</summary>
    public static string Method(string body, string members = "") => $$"""
        class Sample
        {
            private readonly AnthropicClient _client = new();
            private static void Use(string text) { }
            private static void Log(object value) { }
            {{members}}

            public async Task Run(MessageCreateParams request)
            {
                {{body.ReplaceLineEndings("\n        ")}}
            }
        }
        """;

    public static Task Analyzer<TAnalyzer>(string source)
        where TAnalyzer : DiagnosticAnalyzer, new() => Fix<TAnalyzer, EmptyCodeFixProvider>(source, null);

    public static async Task Fix<TAnalyzer, TFix>(string source, string? fixedSource, bool withPrelude = true)
        where TAnalyzer : DiagnosticAnalyzer, new()
        where TFix : CodeFixProvider, new()
    {
        var prelude = withPrelude ? Prelude : "";
        foreach (var version in SdkVersions)
        {
            var test = new CSharpCodeFixTest<TAnalyzer, TFix, DefaultVerifier>
            {
                TestCode = prelude + source,
                ReferenceAssemblies = Net10.AddPackages([new PackageIdentity("Anthropic", version)]),
            };
            if (fixedSource is not null) test.FixedCode = prelude + fixedSource;
            await test.RunAsync();
        }
    }
}
