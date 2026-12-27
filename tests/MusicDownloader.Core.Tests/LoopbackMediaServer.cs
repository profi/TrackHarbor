using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace MusicDownloader.Core.Tests;

// Test-only HTTP fixture. TcpListener avoids Windows HTTP.sys URL reservations and
// supports concurrent requests when FFmpeg seeks within an input.
internal sealed class LoopbackMediaServer : IAsyncDisposable
{
    private readonly TcpListener listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource cancellation = new();
    private readonly Task serving;
    public string Prefix { get; }

    public LoopbackMediaServer(Func<string, string, (string Type, byte[]? Body)> content)
    {
        listener.Start();
        Prefix = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}";
        serving = ServeAsync(content);
    }

    private async Task ServeAsync(Func<string, string, (string Type, byte[]? Body)> content)
    {
        var clients = new List<Task>();
        try
        {
            while (!cancellation.IsCancellationRequested)
            {
                var client = await listener.AcceptTcpClientAsync(cancellation.Token);
                clients.Add(RespondAsync(client, content));
            }
        }
        catch (Exception e) when (e is OperationCanceledException or SocketException or ObjectDisposedException) { }
        finally { await Task.WhenAll(clients); }
    }

    private async Task RespondAsync(TcpClient client, Func<string, string, (string Type, byte[]? Body)> content)
    {
        using (client)
        try
        {
            using var stream = client.GetStream();
            using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
            var request = (await reader.ReadLineAsync(cancellation.Token))?.Split(' ');
            if (request is not { Length: >= 2 }) return;
            string? range = null;
            while (await reader.ReadLineAsync(cancellation.Token) is { Length: > 0 } line)
                if (line.StartsWith("Range: bytes=", StringComparison.OrdinalIgnoreCase))
                    range = line[13..].Trim();
            var path = new Uri(new Uri(Prefix), request[1]).AbsolutePath;
            var (type, body) = content(Prefix, path);
            int start = 0, count = body?.Length ?? 0;
            string header;
            if (body == null)
                header = "HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\nConnection: close\r\n\r\n";
            else if (range != null && TryRange(range, body.Length, out start, out count))
                header = $"HTTP/1.1 206 Partial Content\r\nContent-Type: {type}\r\nAccept-Ranges: bytes\r\nContent-Range: bytes {start}-{start + count - 1}/{body.Length}\r\nContent-Length: {count}\r\nConnection: close\r\n\r\n";
            else if (range != null)
            {
                header = $"HTTP/1.1 416 Range Not Satisfiable\r\nContent-Range: bytes */{body.Length}\r\nContent-Length: 0\r\nConnection: close\r\n\r\n";
                count = 0;
            }
            else
                header = $"HTTP/1.1 200 OK\r\nContent-Type: {type}\r\nAccept-Ranges: bytes\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n";
            await stream.WriteAsync(Encoding.ASCII.GetBytes(header), cancellation.Token);
            if (body != null && count > 0 && request[0] != "HEAD")
                await stream.WriteAsync(body.AsMemory(start, count), cancellation.Token);
        }
        catch (Exception e) when (e is IOException or OperationCanceledException or SocketException or ObjectDisposedException) { }
    }

    private static bool TryRange(string range, int length, out int start, out int count)
    {
        start = count = 0;
        var parts = range.Split('-');
        if (parts.Length != 2 || !int.TryParse(parts[0], out start) || start < 0 || start >= length) return false;
        int end = length - 1;
        if (parts[1].Length != 0 && (!int.TryParse(parts[1], out end) || end < start)) return false;
        count = Math.Min(end, length - 1) - start + 1;
        return true;
    }

    public async ValueTask DisposeAsync()
    {
        cancellation.Cancel();
        listener.Stop();
        try { await serving; }
        finally { cancellation.Dispose(); }
    }
}
