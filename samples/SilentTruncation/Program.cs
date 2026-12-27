using Anthropic;
using Anthropic.Models.Messages;

using var client = new AnthropicClient { ApiKey = "not-needed", HttpClient = new HttpClient(new CannedAnswer()) };

var response = await client.Messages.Create(new MessageCreateParams
{
    Model = "claude-opus-5-6",
    MaxTokens = 32,
    Messages = [new UserMessageParam { Content = "Which allergens are in this menu?" }],
});

if (response.StopReason?.ToString() == "max_tokens")
{
    Console.WriteLine("Cut off. Not shown to the customer.");
    return;
}

var text = string.Concat(response.Content.Select(b => b.TryPickText(out var t) ? t.Text : ""));
Console.WriteLine($"Shown to the customer: {text}");
