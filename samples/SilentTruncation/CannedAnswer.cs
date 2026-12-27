using System.Net;
using System.Text;

/// <summary>Stands in for the API: a real response shape, cut off at the token limit. No key, no cost.</summary>
internal sealed class CannedAnswer : HttpMessageHandler
{
    private const string Body = """
        {"id":"msg_1","type":"message","role":"assistant","model":"claude-opus-5-6",
         "content":[{"type":"text","text":"The menu contains milk, eggs and"}],
         "stop_reason":"max_tokens","stop_sequence":null,
         "usage":{"input_tokens":412,"output_tokens":32}}
        """;

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(Body, Encoding.UTF8, "application/json"),
        });
}
