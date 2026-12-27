using System.Text.Json;
using Anthropic.Models.Messages;
using Xunit;

namespace StopReason.Analyzers.Tests;

/// <summary>
/// The SDK behaviour SRA001 rests on. If a later SDK changes ToString(), this fails and the rule has to go.
/// </summary>
public class SdkContractTests
{
    private static Message MessageWith(string stopReason) => JsonSerializer.Deserialize<Message>($$"""
        {"id":"m","type":"message","role":"assistant","model":"claude-opus-5-6","content":[],
         "stop_reason":"{{stopReason}}","stop_sequence":null,"usage":{"input_tokens":1,"output_tokens":1} }
        """)!;

    [Theory]
    [InlineData("max_tokens")]
    [InlineData("schema_enforcement_failed")] // not a member of the SDK's enum in 13.17.0
    public void ToString_is_json_text_and_the_other_ways_are_not(string reason)
    {
        var stop = MessageWith(reason).StopReason!;

        Assert.Equal($"\"{reason}\"", stop.ToString());
        Assert.False(stop.ToString() == reason);

        Assert.Equal(reason, stop.Raw());
        Assert.True(stop == reason);
    }
}
