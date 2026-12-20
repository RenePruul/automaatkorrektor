using Automaatkorrektor.Core;

namespace Automaatkorrektor.Tests;

public class ServiceEndpointTests
{
    [Theory]
    [InlineData("http://127.0.0.1:8000")]
    [InlineData("http://127.0.0.2:9000")]
    [InlineData("http://localhost:8000")]
    [InlineData("https://LOCALHOST:8443")]
    [InlineData("http://[::1]:8000")]
    public void Loopback_addresses_are_local(string value) =>
        Assert.True(ServiceEndpoint.Parse(value).IsLocal);

    [Theory]
    [InlineData("https://keel.example.ee", "https://keel.example.ee")]
    [InlineData("https://KEEL.example.ee:443", "https://keel.example.ee")]
    [InlineData("https://keel.example.ee:8443", "https://keel.example.ee:8443")]
    [InlineData("https://127.0.0.1.example.ee", "https://127.0.0.1.example.ee")]
    [InlineData("https://õun.ee", "https://xn--un-bka.ee")]
    public void Remote_https_needs_consent_for_its_normalized_origin(string value, string origin)
    {
        var endpoint = ServiceEndpoint.Parse(value);
        Assert.Equal(origin, endpoint.ConsentOrigin?.Display);
        Assert.Equal(origin, endpoint.BaseUrl);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not a url")]
    [InlineData(" http://127.0.0.1:8000")]
    [InlineData("http://127.0.0.1:8000\n")]
    [InlineData("ftp://example.com")]
    [InlineData("http://example.com")]
    [InlineData("http://128.0.0.1:8000")]
    [InlineData("http://127.0.0.1:0")]
    [InlineData("http://127.0.0.1:65536")]
    [InlineData("http://127.0.0.1:")]
    [InlineData("http://127.0.0.999:8000")]
    [InlineData("http://127.1:8000")]
    [InlineData("http://0127.0.0.1:8000")]
    [InlineData("http://2130706433:8000")]
    [InlineData("http://0x7f.0.0.1:8000")]
    [InlineData("http://localhost@example.com")]
    [InlineData("https://user:secret@example.com")]
    [InlineData("https://example.com/api")]
    [InlineData("https://example.com?tenant=1")]
    [InlineData("https://example.com#detect")]
    [InlineData("https://example.com\\@localhost")]
    public void Anything_else_is_rejected(string? value) =>
        Assert.False(ServiceEndpoint.TryParse(value, out _));
}
