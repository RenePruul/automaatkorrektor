using System.Net;
using System.Text.RegularExpressions;

namespace Automaatkorrektor.Core;

/// <summary>The party that receives selected text: scheme, host and effective port.</summary>
public sealed record ServiceOrigin(string Scheme, string Host, int Port)
{
    public string Display => Port == 443 ? $"{Scheme}://{Host}" : $"{Scheme}://{Host}:{Port}";
}

/// <summary>
/// A validated language-service address. Plain HTTP is accepted only for literal
/// loopback hosts, and any other host requires the user's consent.
/// </summary>
public sealed partial record ServiceEndpoint
{
    public static readonly ServiceEndpoint Default = Parse("http://127.0.0.1:8000");

    private ServiceEndpoint(string baseUrl, ServiceOrigin? consentOrigin)
    {
        BaseUrl = baseUrl;
        ConsentOrigin = consentOrigin;
    }

    public string BaseUrl { get; }

    /// <summary>Null when the service runs on this computer and needs no consent.</summary>
    public ServiceOrigin? ConsentOrigin { get; }

    public bool IsLocal => ConsentOrigin is null;

    public static ServiceEndpoint Parse(string value) =>
        TryParse(value, out var endpoint)
            ? endpoint
            : throw new FormatException("Unsupported language service address.");

    public static bool TryParse(
        string? value,
        [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out ServiceEndpoint? endpoint
    )
    {
        endpoint = null;

        // Match the raw text first: System.Uri silently rewrites hosts such as 127.1.
        var match = AddressPattern().Match(value ?? string.Empty);
        if (!match.Success || !Uri.TryCreate(value, UriKind.Absolute, out var uri))
        {
            return false;
        }

        var scheme = match.Groups["scheme"].Value.ToLowerInvariant();
        var rawHost = match.Groups["host"].Value.ToLowerInvariant();
        var port = scheme == "https" ? 443 : 80;
        if (match.Groups["port"] is { Success: true } portGroup)
        {
            port = int.Parse(portGroup.Value, System.Globalization.CultureInfo.InvariantCulture);
        }

        if (port is < 1 or > 65_535)
        {
            return false;
        }

        string host;
        bool isLoopback;
        if (uri.HostNameType == UriHostNameType.IPv6)
        {
            if (!IPAddress.TryParse(rawHost, out var address))
            {
                return false;
            }

            host = $"[{address}]";
            isLoopback = address.Equals(IPAddress.IPv6Loopback);
        }
        else if (uri.HostNameType == UriHostNameType.IPv4)
        {
            if (uri.Host != rawHost)
            {
                return false;
            }

            host = rawHost;
            isLoopback = rawHost.StartsWith("127.", StringComparison.Ordinal);
        }
        else
        {
            if (uri.HostNameType != UriHostNameType.Dns || rawHost.All(c => char.IsDigit(c) || c == '.'))
            {
                return false;
            }

            // The ASCII form is shown to the user, so look-alike letters stay visible.
            host = uri.IdnHost.ToLowerInvariant();
            isLoopback = host == "localhost";
        }

        if (scheme != "https" && !isLoopback)
        {
            return false;
        }

        var isDefaultPort = port == (scheme == "https" ? 443 : 80);
        endpoint = new ServiceEndpoint(
            isDefaultPort ? $"{scheme}://{host}" : $"{scheme}://{host}:{port}",
            isLoopback ? null : new ServiceOrigin(scheme, host, port)
        );
        return true;
    }

    [GeneratedRegex(
        @"\A(?<scheme>https?)://(?<host>\[[0-9a-f:.]+\]|[^\s/\\:?#@%\[\]]+)(:(?<port>[0-9]{1,5}))?\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant
    )]
    private static partial Regex AddressPattern();
}
