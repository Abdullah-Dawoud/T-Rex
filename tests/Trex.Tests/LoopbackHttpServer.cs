using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Trex.Tests;

/// <summary>Bounded HTTP/1.1 fixture using a private ephemeral socket, without HTTP.sys registration.</summary>
internal sealed class LoopbackHttpServer : IDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stopping = new();
    private readonly Task _serving;
    public int Port { get; }

    public LoopbackHttpServer(Func<string, string, string> respond) : this((path, body) => Encoding.UTF8.GetBytes(respond(path, body)), "application/json; charset=utf-8") { }

    public LoopbackHttpServer(Func<string, string, byte[]> respond, string contentType = "application/octet-stream")
    {
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _serving = ServeAsync(respond, contentType);
    }

    private async Task ServeAsync(Func<string, string, byte[]> respond, string contentType)
    {
        try
        {
            while (true)
            {
                using var client = await _listener.AcceptTcpClientAsync(_stopping.Token).ConfigureAwait(false);
                using var requestTimeout = CancellationTokenSource.CreateLinkedTokenSource(_stopping.Token);
                requestTimeout.CancelAfter(TimeSpan.FromSeconds(15));
                var token = requestTimeout.Token;
                await using var stream = client.GetStream();
                var header = new List<byte>();
                var single = new byte[1];
                while (header.Count < 16 * 1024)
                {
                    if (await stream.ReadAsync(single, token).ConfigureAwait(false) == 0) throw new IOException("Incomplete fixture request headers.");
                    header.Add(single[0]);
                    if (header.Count >= 4 && header[^4] == '\r' && header[^3] == '\n' && header[^2] == '\r' && header[^1] == '\n') break;
                }
                if (header.Count == 16 * 1024) throw new IOException("Fixture request headers exceed limit.");
                var lines = Encoding.ASCII.GetString(header.ToArray()).Split("\r\n");
                var lengthHeader = lines.FirstOrDefault(line => line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase));
                var length = lengthHeader is null ? 0 : int.Parse(lengthHeader.Split(':', 2)[1].Trim(), System.Globalization.CultureInfo.InvariantCulture);
                if (length is < 0 or > 1024 * 1024) throw new IOException("Fixture request body exceeds limit.");
                byte[] request;
                // JsonContent streams requests with chunked framing on HTTP/1.1.
                if (lines.Any(line => line.Equals("Transfer-Encoding: chunked", StringComparison.OrdinalIgnoreCase)))
                {
                    using var body = new MemoryStream();
                    while (true)
                    {
                        var chunkHeader = await ReadLineAsync(stream, token).ConfigureAwait(false);
                        var size = int.Parse(chunkHeader.Split(';', 2)[0], System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture);
                        if (size < 0 || body.Length + size > 1024 * 1024) throw new IOException("Fixture request body exceeds limit.");
                        if (size == 0)
                        {
                            // Consume bounded trailers through the final empty line.
                            for (var trailers = 0; ; trailers++)
                            {
                                if (trailers >= 100) throw new IOException("Fixture request has too many trailers.");
                                if ((await ReadLineAsync(stream, token).ConfigureAwait(false)).Length == 0) break;
                            }
                            break;
                        }
                        var chunk = new byte[size];
                        await stream.ReadExactlyAsync(chunk, token).ConfigureAwait(false);
                        body.Write(chunk);
                        if ((await ReadLineAsync(stream, token).ConfigureAwait(false)).Length != 0) throw new IOException("Invalid fixture chunk terminator.");
                    }
                    request = body.ToArray();
                }
                else
                {
                    request = new byte[length];
                    await stream.ReadExactlyAsync(request, token).ConfigureAwait(false);
                }
                var response = respond(lines[0].Split(' ')[1], Encoding.UTF8.GetString(request));
                var responseHeader = Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: {contentType}\r\nContent-Length: {response.Length}\r\nConnection: close\r\n\r\n");
                await stream.WriteAsync(responseHeader, token).ConfigureAwait(false);
                await stream.WriteAsync(response, token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (_stopping.IsCancellationRequested) { }
        catch (SocketException) when (_stopping.IsCancellationRequested) { }
        catch (ObjectDisposedException) when (_stopping.IsCancellationRequested) { }
    }

    private static async Task<string> ReadLineAsync(NetworkStream stream, CancellationToken token)
    {
        var bytes = new List<byte>();
        var single = new byte[1];
        while (bytes.Count < 16 * 1024)
        {
            if (await stream.ReadAsync(single, token).ConfigureAwait(false) == 0) throw new IOException("Incomplete fixture request line.");
            bytes.Add(single[0]);
            if (bytes.Count >= 2 && bytes[^2] == '\r' && bytes[^1] == '\n') return Encoding.ASCII.GetString(bytes.ToArray(), 0, bytes.Count - 2);
        }
        throw new IOException("Fixture request line exceeds limit.");
    }

    public void Dispose()
    {
        _stopping.Cancel();
        _listener.Stop();
        try { _serving.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult(); }
        finally { _stopping.Dispose(); }
    }
}
