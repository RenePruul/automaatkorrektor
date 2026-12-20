using System.Text.Json;
using Automaatkorrektor.Core;

namespace Automaatkorrektor.Tests;

/// <summary>Uses a real loopback server, so the actual transport settings are tested.</summary>
public class LanguageApiClientTests
{
    [Theory]
    [InlineData("jah", LanguageVerdict.Estonian)]
    [InlineData("ei", LanguageVerdict.NotEstonian)]
    [InlineData("ebakindel", LanguageVerdict.Uncertain)]
    public async Task Each_verdict_is_mapped_and_only_the_text_is_sent(string verdict, LanguageVerdict expected)
    {
        using var server = new LoopbackServer(200, $$"""{"verdict":"{{verdict}}"}""");
        Assert.Equal(expected, await Detect(server, "Tere, õhtu! 👋"));

        var request = Assert.Single(server.Requests);
        Assert.StartsWith("POST /detect HTTP/1.1", request);
        Assert.Contains("Content-Length:", request);
        var body = JsonDocument.Parse(request[(request.IndexOf("\r\n\r\n", StringComparison.Ordinal) + 4)..]);
        var property = Assert.Single(body.RootElement.EnumerateObject());
        Assert.Equal("text", property.Name);
        Assert.Equal("Tere, õhtu! 👋", property.Value.GetString());
    }

    [Theory]
    [InlineData(200, "{}", DetectionFailure.InvalidResponse)]
    [InlineData(200, "not json", DetectionFailure.InvalidResponse)]
    [InlineData(200, "[]", DetectionFailure.InvalidResponse)]
    [InlineData(200, "{\"verdict\":1}", DetectionFailure.InvalidResponse)]
    [InlineData(200, "{\"verdict\":\"maybe\"}", DetectionFailure.Incompatible)]
    [InlineData(404, "", DetectionFailure.OtherHttpError)]
    [InlineData(429, "", DetectionFailure.RateLimited)]
    [InlineData(503, "", DetectionFailure.ServerError)]
    public async Task Bad_responses_map_to_failures(int status, string body, DetectionFailure expected)
    {
        using var server = new LoopbackServer(status, body);
        Assert.Equal(expected, await Failure(server));
    }

    [Fact]
    public async Task Redirects_are_not_followed()
    {
        using var target = new LoopbackServer(200, """{"verdict":"jah"}""");
        using var server = new LoopbackServer(307, "", $"Location: {target.Url}/detect\r\n");
        Assert.Equal(DetectionFailure.OtherHttpError, await Failure(server));
        Assert.Empty(target.Requests);
    }

    [Fact]
    public async Task Oversized_response_is_invalid()
    {
        using var server = new LoopbackServer(200, new string(' ', 70_000) + """{"verdict":"jah"}""");
        Assert.Equal(DetectionFailure.InvalidResponse, await Failure(server));
    }

    [Fact]
    public async Task Silent_server_times_out_and_cancellation_stays_cancellation()
    {
        using var server = new LoopbackServer(status: null, "");
        using var client = new LanguageApiClient(TimeSpan.FromMilliseconds(200));
        var endpoint = ServiceEndpoint.Parse(server.Url);
        var error = await Assert.ThrowsAsync<DetectionException>(
            () => client.DetectAsync("Tere", endpoint, CancellationToken.None)
        );
        Assert.Equal(DetectionFailure.Timeout, error.Failure);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => client.DetectAsync("Tere", endpoint, new CancellationToken(canceled: true))
        );
    }

    [Fact]
    public async Task Stopped_service_is_unavailable()
    {
        var server = new LoopbackServer(200, "");
        var url = server.Url;
        server.Dispose();
        using var client = new LanguageApiClient(TimeSpan.FromSeconds(10));
        var error = await Assert.ThrowsAsync<DetectionException>(
            () => client.DetectAsync("Tere", ServiceEndpoint.Parse(url), CancellationToken.None)
        );
        Assert.Equal(DetectionFailure.Unavailable, error.Failure);
    }

    private static async Task<LanguageVerdict> Detect(LoopbackServer server, string text)
    {
        using var client = new LanguageApiClient();
        return await client.DetectAsync(text, ServiceEndpoint.Parse(server.Url), CancellationToken.None);
    }

    private static async Task<DetectionFailure> Failure(LoopbackServer server) =>
        (await Assert.ThrowsAsync<DetectionException>(() => Detect(server, "Tere"))).Failure;
}
