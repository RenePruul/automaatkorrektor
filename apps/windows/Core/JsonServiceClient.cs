using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;

namespace Automaatkorrektor.Core;

public enum ServiceFailure
{
    Timeout,
    Unavailable,
    InsecureConnection,
    RateLimited,
    SentenceTooLong,
    TooManyLines,
    InvalidResponse,
    ServerError,
    OtherHttpError,
}

public sealed class ServiceException(ServiceFailure failure, Exception? cause = null)
    : Exception(failure.ToString(), cause)
{
    public ServiceFailure Failure { get; } = failure;
}

/// <summary>Sends one JSON request at a time: no redirects, cookies, credentials, cache or retries.</summary>
internal sealed class JsonServiceClient(TimeSpan timeout, int maximumResponseBytes) : IDisposable
{
    private readonly HttpClient _http = new(
        new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            Credentials = null,
        }
    )
    {
        Timeout = Timeout.InfiniteTimeSpan,
        MaxResponseContentBufferSize = maximumResponseBytes,
    };

    /// <exception cref="ServiceException">The service did not give a usable answer.</exception>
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
            throw new ServiceException(ServiceFailure.Timeout);
        }
        catch (HttpRequestException error)
        {
            cancellation.ThrowIfCancellationRequested();
            throw new ServiceException(
                error.HttpRequestError switch
                {
                    HttpRequestError.SecureConnectionError => ServiceFailure.InsecureConnection,
                    HttpRequestError.ConfigurationLimitExceeded => ServiceFailure.InvalidResponse,
                    _ => ServiceFailure.Unavailable,
                },
                error
            );
        }
    }

    public void Dispose() => _http.Dispose();

    private static void ThrowForStatus(HttpStatusCode status)
    {
        if ((int)status is >= 200 and <= 299)
        {
            return;
        }

        throw new ServiceException(
            (int)status switch
            {
                413 => ServiceFailure.SentenceTooLong,
                429 => ServiceFailure.RateLimited,
                >= 500 and <= 599 => ServiceFailure.ServerError,
                _ => ServiceFailure.OtherHttpError,
            },
            new HttpRequestException(message: null, inner: null, status)
        );
    }
}
