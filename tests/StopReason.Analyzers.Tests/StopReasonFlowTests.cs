using System.Threading.Tasks;
using Xunit;
using static StopReason.Analyzers.Tests.Verify;

namespace StopReason.Analyzers.Tests;

public class StopReasonFlowTests
{
    private const string Create = "var message = await _client.Messages.Create(request);\n";
    private const string Read = "\nUse(string.Concat(message.Content.Select(b => b.TryPickText(out var t) ? t.Text : \"\")));";

    private const string JsonRequest =
        "static OutputConfig Json() => new() { Format = new JsonOutputFormat { Schema = new Dictionary<string, JsonElement>() } };";

    private static Task Check(string body, string members = "") => Analyzer<StopReasonFlowAnalyzer>(Method(body, members));

    // ---- SRA002 ----

    [Theory]
    [InlineData("var message = await _client.Messages.Create(request);\nforeach (var b in {|SRA002:message.Content|}) Log(b);\nLog(message.Usage.OutputTokens);")]
    [InlineData("var message = await _client.Messages.Create(request).ConfigureAwait(false);\nLog({|SRA002:message.Content|});")]
    [InlineData("var message = _client.Messages.Create(request).GetAwaiter().GetResult();\nLog({|SRA002:message.Content|});")]
    [InlineData("var message = await _client.Messages.CreateStreaming(request).Aggregate();\nLog({|SRA002:message.Content|});")]
    [InlineData("Message message;\ntry { message = await _client.Messages.Create(request); } catch (Exception e) { Log(e); throw; }\nLog({|SRA002:message.Content|});")]
    [InlineData("Message? message = null;\nmessage = await _client.Messages.Create(request);\nif (message is not null) Log({|SRA002:message.Content|});")]
    [InlineData("Log({|SRA002:(await _client.Messages.Create(request)).Content|});")]
    [InlineData("var message = await _client.Messages.Create(request);\nLog({|SRA002:message.Content|});\nLog(message.Content.Count);")] // once per message
    public Task Reports_content_read_without_a_stop_reason(string body) => Check(body);

    [Fact]
    public Task Reports_typed_structured_output() => Check(
        """
        var message = await _client.Messages.Create<Answer>(request);
        Log({|SRA002:message.Content|}.Select(b => b.Parsed()).First()!);
        """, "public record Answer { public string Name { get; set; } = \"\"; }");

    [Theory]
    [InlineData(Create + "if (message.StopReason != \"end_turn\") return;" + Read)]
    [InlineData(Create + "Func<bool> done = () => message.StopReason == \"end_turn\";" + Read)]
    [InlineData(Create + "Log(message);" + Read)] // handed on: the check may be there
    [InlineData(Create + "var copy = message;" + Read)]
    [InlineData(Create + "Log(message.Usage.OutputTokens);")] // content never read
    [InlineData("var message = JsonSerializer.Deserialize<Message>(\"{}\")!;" + Read)] // not a call to the model
    public Task Stays_quiet_when_it_is_checked_or_cannot_be_known(string body) => Check(body);

    [Fact]
    public Task Stays_quiet_on_a_parameter_because_the_caller_may_have_checked() => Check(
        "await Task.Yield();", "static int Count(Message message) => message.Content.Count;");

    [Fact]
    public Task Ignores_a_message_type_that_only_shares_the_name() => Fix<StopReasonFlowAnalyzer, Microsoft.CodeAnalysis.Testing.EmptyCodeFixProvider>(
        """
        class Message { public string Content = ""; public string? StopReason; }
        class Sample
        {
            Anthropic.AnthropicClient? _client;
            static Message Create() => new();
            string Run() { var message = Create(); return message.Content; }
        }
        """, null, withPrelude: false);

    // ---- SRA003 ----

    [Theory]
    [InlineData("if ({|SRA003:message.StopReason == \"refusal\"|} || message.StopReason == \"max_tokens\") throw new Exception($\"{message.StopReason}\");")]
    [InlineData("if ({|SRA003:message.StopReason == Anthropic.Models.Messages.StopReason.MaxTokens|}) return;")]
    [InlineData("if ({|SRA003:message.StopReason?.Raw() is \"refusal\" or \"max_tokens\"|}) return;")]
    [InlineData("if ({|SRA003:message.StopReason == \"refusal\"|}) return;\nLog(message.StopReason!);\nstring.Format(\"{0} {1} {2} {3}\", 1, 2, 3, message.StopReason);")] // logging is not a check
    [InlineData("var stop = message.StopReason?.Raw();\nif ({|SRA003:stop == \"max_tokens\"|}) return;")]
    [InlineData("{|SRA003:switch (message.StopReason?.Raw()) { case \"max_tokens\": return; }|}")]
    public Task Reports_a_deny_list_in_front_of_json(string check) => Check(Create + check + Read, JsonRequest);

    [Theory]
    [InlineData("if (message.StopReason != \"end_turn\") return;")]
    [InlineData("if (message.StopReason == \"max_tokens\") return;\nif (message.StopReason != Anthropic.Models.Messages.StopReason.EndTurn) return;")]
    [InlineData("if (message.StopReason?.Raw() is \"refusal\" or \"max_tokens\" or \"schema_enforcement_failed\") return;")]
    [InlineData("switch (message.StopReason?.Raw()) { case \"max_tokens\": return; default: Log(1); break; }")]
    [InlineData("var stop = message.StopReason?.Raw();\nif (stop == \"max_tokens\") return;\nUse(stop!);")] // passed on
    [InlineData("var known = Console.ReadLine();\nif (message.StopReason == known) return;")]
    [InlineData("if (message.StopReason is null) return;")]
    public Task Stays_quiet_on_an_allow_list_or_an_unknown_use(string check) => Check(Create + check + Read, JsonRequest);

    [Fact]
    public Task Stays_quiet_on_a_deny_list_in_front_of_free_text() =>
        Check(Create + "if (message.StopReason == \"max_tokens\") return;" + Read);
}
