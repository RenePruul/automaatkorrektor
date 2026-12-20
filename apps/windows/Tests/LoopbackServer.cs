using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Automaatkorrektor.Tests;

/// <summary>A real loopback server that gives every request the same or a chosen answer.</summary>
internal sealed class LoopbackServer : IDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly List<TcpClient> _clients = [];

    public LoopbackServer(int? status, string body, string headers = "")
        : this(status, _ => body, headers) { }

    /// <param name="respond">Returns the response body for a request body.</param>
    public LoopbackServer(int? status, Func<string, string> respond, string headers = "")
    {
        _listener.Start();
        _ = AcceptAsync(status, respond, headers);
    }

    public string Url => $"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}";

    public List<string> Requests { get; } = [];

    public void Dispose()
    {
        _listener.Stop();
        _clients.ForEach(client => client.Dispose());
    }

    private async Task AcceptAsync(int? status, Func<string, string> respond, string headers)
    {
        try
        {
            while (true)
            {
                var client = await _listener.AcceptTcpClientAsync();
                lock (_clients)
                {
                    _clients.Add(client);
                }

                _ = ServeAsync(client, status, respond, headers);
            }
        }
        catch (Exception error) when (error is SocketException or ObjectDisposedException)
        {
            // The test finished.
        }
    }

    private async Task ServeAsync(TcpClient client, int? status, Func<string, string> respond, string headers)
    {
        try
        {
            var stream = client.GetStream();
            var buffer = new byte[8192];
            var received = new MemoryStream();
            while (!IsComplete(Encoding.UTF8.GetString(received.ToArray())))
            {
                var count = await stream.ReadAsync(buffer);
                if (count == 0)
                {
                    return;
                }

                received.Write(buffer, 0, count);
            }

            var request = Encoding.UTF8.GetString(received.ToArray());
            lock (Requests)
            {
                Requests.Add(request);
            }

            if (status is { } code)
            {
                var body = respond(request[(request.IndexOf("\r\n\r\n", StringComparison.Ordinal) + 4)..]);
                var response =
                    $"HTTP/1.1 {code} X\r\n{headers}Content-Length: {Encoding.UTF8.GetByteCount(body)}\r\nConnection: close\r\n\r\n{body}";
                await stream.WriteAsync(Encoding.UTF8.GetBytes(response));
            }
        }
        catch (Exception error) when (error is IOException or SocketException or ObjectDisposedException)
        {
            // The test finished and closed the connection.
        }
    }

    private static bool IsComplete(string request)
    {
        var end = request.IndexOf("\r\n\r\n", StringComparison.Ordinal);
        if (end < 0)
        {
            return false;
        }

        var length = request
            .Split("\r\n")
            .First(line => line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
            .Split(':')[1];
        return Encoding.UTF8.GetByteCount(request[(end + 4)..]) >= int.Parse(length);
    }
}
