using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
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

/// <summary>Sends one request per check: no redirects, cookies, credentials, cache or retries.</summary>
public sealed class LanguageApiClient : ILanguageDetector, IDisposable
{
    private const int MaximumResponseBytes = 64 * 1024;
    private readonly HttpClient _local;
    private readonly HttpClient _remote;
    private readonly TimeSpan _timeout;

    public LanguageApiClient(TimeSpan? timeout = null)
    {
        _timeout = timeout ?? TimeSpan.FromSeconds(3);

        // A system proxy must never see text meant for a service on this computer.
        _local = CreateClient(useProxy: false);
        _remote = CreateClient(useProxy: true);
    }

    public async Task<LanguageVerdict> DetectAsync(
        string text,
        ServiceEndpoint endpoint,
        CancellationToken cancellation
    )
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        deadline.CancelAfter(_timeout);

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, endpoint.BaseUrl + "/detect")
            {
                Content = JsonContent.Create(new { text }),
            };
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

            // Known length instead of chunked transfer, which simple local servers reject.
            await request.Content.LoadIntoBufferAsync(deadline.Token);

            var client = endpoint.IsLocal ? _local : _remote;
            using var response = await client.SendAsync(request, deadline.Token);
            ThrowForStatus(response.StatusCode);
            return ParseVerdict(await response.Content.ReadAsByteArrayAsync(deadline.Token));
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
        {
            throw new DetectionException(DetectionFailure.Timeout);
        }
        catch (HttpRequestException error)
        {
            cancellation.ThrowIfCancellationRequested();
            throw new DetectionException(
                error.HttpRequestError switch
                {
                    HttpRequestError.SecureConnectionError => DetectionFailure.InsecureConnection,
                    HttpRequestError.ConfigurationLimitExceeded => DetectionFailure.InvalidResponse,
                    _ => DetectionFailure.Unavailable,
                }
            );
        }
    }

    public void Dispose()
    {
        _local.Dispose();
        _remote.Dispose();
    }

    private static HttpClient CreateClient(bool useProxy) =>
        new(
            new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                UseCookies = false,
                UseProxy = useProxy,
                Credentials = null,
            }
        )
        {
            Timeout = Timeout.InfiniteTimeSpan,
            MaxResponseContentBufferSize = MaximumResponseBytes,
        };

    private static void ThrowForStatus(HttpStatusCode status)
    {
        switch ((int)status)
        {
            case >= 200 and <= 299:
                return;
            case 429:
                throw new DetectionException(DetectionFailure.RateLimited);
            case >= 500 and <= 599:
                throw new DetectionException(DetectionFailure.ServerError);
            default:
                throw new DetectionException(DetectionFailure.OtherHttpError);
        }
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
