using System.Threading.Tasks;
using Xunit;
using static StopReason.Analyzers.Tests.Verify;

namespace StopReason.Analyzers.Tests;

public class QuotedComparisonTests
{
    private const string Create = "var message = await _client.Messages.Create(request);\n";

    private static Task Reports(string body) => Analyzer<QuotedComparisonAnalyzer>(Method(Create + body));

    private static Task Fixes(string before, string after) =>
        Fix<QuotedComparisonAnalyzer, QuotedComparisonCodeFixProvider>(Method(Create + before), Method(Create + after));

    [Theory]
    [InlineData(
        """if ({|SRA001:message.StopReason?.ToString() == "max_tokens"|}) Log(1);""",
        """if (message.StopReason?.Raw() == "max_tokens") Log(1);""")]
    [InlineData(
        """if ({|SRA001:"end_turn" != message.StopReason!.ToString()|}) Log(1);""",
        """if ("end_turn" != message.StopReason!.Raw()) Log(1);""")]
    [InlineData(
        """if ({|SRA001:message?.StopReason?.ToString() == "refusal"|}) Log(1);""",
        """if (message?.StopReason?.Raw() == "refusal") Log(1);""")]
    [InlineData(
        """if ({|SRA001:message.StopReason?.ToString() is "refusal" or "max_tokens"|}) Log(1);""",
        """if (message.StopReason?.Raw() is "refusal" or "max_tokens") Log(1);""")]
    [InlineData(
        """if ({|SRA001:string.Equals(message.StopReason?.ToString(), "refusal", StringComparison.OrdinalIgnoreCase)|}) Log(1);""",
        """if (string.Equals(message.StopReason?.Raw(), "refusal", StringComparison.OrdinalIgnoreCase)) Log(1);""")]
    [InlineData(
        """if ({|SRA001:message.StopReason!.ToString().Equals("refusal")|}) Log(1);""",
        """if (message.StopReason!.Raw().Equals("refusal")) Log(1);""")]
    [InlineData(
        """switch ({|SRA001:message.StopReason?.ToString()|}) { case "max_tokens": Log(1); break; }""",
        """switch (message.StopReason?.Raw()) { case "max_tokens": Log(1); break; }""")]
    [InlineData(
        """Log({|SRA001:message.StopReason?.ToString()|} switch { "end_turn" => 1, _ => 2 });""",
        """Log(message.StopReason?.Raw() switch { "end_turn" => 1, _ => 2 });""")]
    [InlineData(
        """if ({|SRA001:(message.StopReason?.ToString() ?? "none") == "max_tokens"|}) Log(1);""",
        """if ((message.StopReason?.Raw() ?? "none") == "max_tokens") Log(1);""")]
    [InlineData(
        "if ({|SRA001:message.StopReason?.ToString() == \"max_tokens\"|}) Log(1);\nif ({|SRA001:message.StopReason?.ToString() == \"refusal\"|}) Log(2);",
        "if (message.StopReason?.Raw() == \"max_tokens\") Log(1);\nif (message.StopReason?.Raw() == \"refusal\") Log(2);")]
    public Task Reports_and_fixes(string before, string after) => Fixes(before, after);

    [Theory]
    [InlineData("var stop = message.StopReason?.ToString();\nif ({|SRA001:stop == \"max_tokens\"|}) Log(1);")]
    [InlineData("var stop = message.StopReason?.ToString() ?? \"\";\nif ({|SRA001:stop is \"refusal\" or \"max_tokens\"|}) Log(1);")]
    public Task Through_a_local_it_reports_but_offers_no_fix(string body)
    {
        var source = Method(Create + body);
        return Fix<QuotedComparisonAnalyzer, QuotedComparisonCodeFixProvider>(source, source);
    }

    [Theory]
    // The correct forms.
    [InlineData("""if (message.StopReason == "max_tokens") Log(1);""")]
    [InlineData("""if (message.StopReason?.Raw() == "max_tokens") Log(1);""")]
    [InlineData("""if (message.StopReason == Anthropic.Models.Messages.StopReason.MaxTokens) Log(1);""")]
    // These do match, ugly as they are.
    [InlineData("""if (message.StopReason?.ToString() == "\"max_tokens\"") Log(1);""")]
    [InlineData("""if (message.StopReason?.ToString().Trim('"') == "max_tokens") Log(1);""")]
    [InlineData("""if (message.StopReason?.ToString().Contains("max_tokens") == true) Log(1);""")]
    // Asking whether there is a value at all.
    [InlineData("""if (message.StopReason?.ToString() == null) Log(1);""")]
    [InlineData("""if (string.Equals(message.StopReason?.ToString(), "")) Log(1);""")]
    [InlineData("""if ((message.StopReason?.ToString() ?? "none") == "none") Log(1);""")]
    // Not a comparison, or with something unknown.
    [InlineData("""Log(message.StopReason?.ToString());""")]
    [InlineData("""var other = Console.ReadLine(); if (message.StopReason?.ToString() == other) Log(1);""")]
    // The local is overwritten, so its value is not known.
    [InlineData("var stop = message.StopReason?.ToString();\nstop = stop?.Trim('\"');\nif (stop == \"max_tokens\") Log(1);")]
    public Task Stays_quiet(string body) => Reports(body);

    [Fact]
    public Task Known_gap_the_text_is_not_followed_into_or_out_of_another_method() => Analyzer<QuotedComparisonAnalyzer>(Method(
        Create + """
        if (Name(message) == "pause_turn") Log(1);
        if (IsRefusal(message.StopReason?.ToString())) Log(2);
        """,
        """
        static string? Name(Message message) => message.StopReason?.ToString();
            static bool IsRefusal(string? stop) => stop == "refusal";
        """));

    [Fact]
    public Task Covers_every_string_enum_in_the_sdk_not_only_stop_reason() => Analyzer<QuotedComparisonAnalyzer>(Method(
        """
        var effort = new OutputConfig { Effort = Effort.High }.Effort;
        if ({|SRA001:effort?.ToString() == "high"|}) Log(1);
        """));

    [Fact]
    public Task Covers_the_beta_message() => Analyzer<QuotedComparisonAnalyzer>(Method(
        """
        Anthropic.Models.Beta.Messages.BetaMessage beta = null!;
        if ({|SRA001:beta.StopReason?.ToString() == "refusal"|}) Log(1);
        """));

    [Fact]
    public Task Ignores_a_type_that_only_shares_the_name() => Fix<QuotedComparisonAnalyzer, QuotedComparisonCodeFixProvider>(
        """
        class ApiEnum<TRaw, TEnum> { public override string ToString() => "max_tokens"; }
        class Message { public ApiEnum<string, int> StopReason = new(); }
        class Sample
        {
            Anthropic.AnthropicClient? _client;
            bool Run(Message message) => message.StopReason.ToString() == "max_tokens";
        }
        """, null, withPrelude: false);
}
