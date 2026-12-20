using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;

namespace Automaatkorrektor.Core;

/// <summary>Sends one JSON request at a time: no redirects, cookies, credentials, cache or retries.</summary>
internal sealed class JsonServiceClient(bool useProxy, TimeSpan timeout, int maximumResponseBytes) : IDisposable
{
    private readonly HttpClient _http = new(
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
        MaxResponseContentBufferSize = maximumResponseBytes,
    };

    /// <exception cref="DetectionException">The service did not give a usable answer.</exception>
    public async Task<byte[]> PostAsync<T>(string address, T body, CancellationToken cancellation)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        deadline.CancelAfter(timeout);

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, address) { Content = JsonContent.Create(body) };
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

            // Known length instead of chunked transfer, which simple local servers reject.
            await request.Content.LoadIntoBufferAsync(deadline.Token);

            using var response = await _http.SendAsync(request, deadline.Token);
            ThrowForStatus(response.StatusCode);
            return await response.Content.ReadAsByteArrayAsync(deadline.Token);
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

    public void Dispose() => _http.Dispose();

    private static void ThrowForStatus(HttpStatusCode status)
    {
        switch ((int)status)
        {
            case >= 200 and <= 299:
                return;
            case 413:
                throw new DetectionException(DetectionFailure.SentenceTooLong);
            case 429:
                throw new DetectionException(DetectionFailure.RateLimited);
            case >= 500 and <= 599:
                throw new DetectionException(DetectionFailure.ServerError);
            default:
                throw new DetectionException(DetectionFailure.OtherHttpError);
        }
    }
}
