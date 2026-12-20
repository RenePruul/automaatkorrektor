using System.Text.Json;

namespace Automaatkorrektor.Core;

public enum LanguageVerdict
{
    Estonian,
    NotEstonian,
    Uncertain,
}

public enum DetectionFailure
{
    Timeout,
    Unavailable,
    InsecureConnection,
    RateLimited,
    SentenceTooLong,
    TooManyLines,
    Incompatible,
    InvalidResponse,
    ServerError,
    OtherHttpError,
}

public sealed class DetectionException(DetectionFailure failure) : Exception(failure.ToString())
{
    public DetectionFailure Failure { get; } = failure;
}

public interface ILanguageDetector
{
    Task<LanguageVerdict> DetectAsync(string text, ServiceEndpoint endpoint, CancellationToken cancellation);
}

public sealed class LanguageApiClient : ILanguageDetector, IDisposable
{
    private const int MaximumResponseBytes = 64 * 1024;
    private readonly JsonServiceClient _local;
    private readonly JsonServiceClient _remote;

    public LanguageApiClient(TimeSpan? timeout = null)
    {
        var limit = timeout ?? TimeSpan.FromSeconds(3);

        // A system proxy must never see text meant for a service on this computer.
        _local = new JsonServiceClient(useProxy: false, limit, MaximumResponseBytes);
        _remote = new JsonServiceClient(useProxy: true, limit, MaximumResponseBytes);
    }

    public async Task<LanguageVerdict> DetectAsync(
        string text,
        ServiceEndpoint endpoint,
        CancellationToken cancellation
    )
    {
        var client = endpoint.IsLocal ? _local : _remote;
        return ParseVerdict(await client.PostAsync(endpoint.BaseUrl + "/detect", new { text }, cancellation));
    }

    public void Dispose()
    {
        _local.Dispose();
        _remote.Dispose();
    }

    private static LanguageVerdict ParseVerdict(byte[] body)
    {
        string? verdict;
        try
        {
            using var document = JsonDocument.Parse(body);
            verdict =
                document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("verdict", out var property)
                && property.ValueKind == JsonValueKind.String
                    ? property.GetString()
                    : null;
        }
        catch (JsonException)
        {
            verdict = null;
        }

        return verdict switch
        {
            "jah" => LanguageVerdict.Estonian,
            "ei" => LanguageVerdict.NotEstonian,
            "ebakindel" => LanguageVerdict.Uncertain,
            null => throw new DetectionException(DetectionFailure.InvalidResponse),
            _ => throw new DetectionException(DetectionFailure.Incompatible),
        };
    }
}
