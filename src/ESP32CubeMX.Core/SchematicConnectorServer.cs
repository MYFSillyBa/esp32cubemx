using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Globalization;

namespace ESP32CubeMX.Core;

/// <summary>
/// A loopback-only HTTP endpoint that exists only after the user starts an import/update from ESP32CubeMX.
/// The EasyEDA Pro extension is the HTTP client: it discovers this endpoint, polls for "read" commands,
/// then posts the current schematic snapshot. No port is opened at application startup.
/// </summary>
public sealed class SchematicConnectorServer : IAsyncDisposable
{
    public const string ServiceName = "esp32cubemx-connector";
    public static readonly int[] Ports = Enumerable.Range(41720, 10).ToArray();

    private TcpListener? listener;
    private CancellationTokenSource? cancellation;
    private Task? acceptLoop;
    private readonly TaskCompletionSource<string> snapshot = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly string requestId = Guid.NewGuid().ToString("N");

    public int Port { get; private set; }
    public string RequestId => requestId;

    private SchematicConnectorServer() { }

    public static SchematicConnectorServer Start(CancellationToken token = default)
    {
        SchematicConnectorServer server = new();
        foreach (int port in Ports)
        {
            TcpListener candidate = new(IPAddress.Loopback, port);
            try
            {
                candidate.Start();
                server.listener = candidate;
                server.Port = port;
                break;
            }
            catch (SocketException)
            {
                candidate.Stop();
            }
        }
        if (server.listener is null)
            throw new InvalidOperationException($"无法在本机回环地址打开端口（已尝试 {Ports[0]}–{Ports[^1]}）。请关闭占用这些端口的程序后重试。");
        server.cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        server.acceptLoop = server.AcceptLoopAsync(server.cancellation.Token);
        return server;
    }

    public Task<string> WaitForSnapshotAsync(CancellationToken token = default) => snapshot.Task.WaitAsync(token);

    private async Task AcceptLoopAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await listener!.AcceptTcpClientAsync(token).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (SocketException) { break; }
            _ = HandleClientAsync(client, token);
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken token)
    {
        try
        {
            client.NoDelay = true;
            using NetworkStream stream = client.GetStream();
            using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            Request? request = await ReadRequestAsync(stream, timeout.Token).ConfigureAwait(false);
            if (request is null) return;
            if (request.Method == "OPTIONS")
            {
                await RespondAsync(stream, 204, "", timeout.Token).ConfigureAwait(false);
                return;
            }
            if (request.Method == "GET" && request.Path is "/esp32cubemx/ping" or "/esp32cubemx/health")
            {
                await RespondAsync(stream, 200, $"{{\"service\":\"{ServiceName}\",\"server\":\"ESP32CubeMX\",\"protocol\":1}}", timeout.Token).ConfigureAwait(false);
                return;
            }
            if (request.Method == "GET" && request.Path == "/esp32cubemx/poll")
            {
                await RespondAsync(stream, 200, $"{{\"command\":\"read\",\"requestId\":\"{requestId}\"}}", timeout.Token).ConfigureAwait(false);
                return;
            }
            if (request.Method == "POST" && request.Path == "/esp32cubemx/snapshot")
            {
                if(!string.Equals(request.RequestId,requestId,StringComparison.Ordinal))
                {
                    await RespondAsync(stream,403,"{\"ok\":false,\"error\":\"invalid request id\"}",timeout.Token).ConfigureAwait(false);
                    return;
                }
                if (request.Body.Length == 0)
                {
                    await RespondAsync(stream, 400, "{\"ok\":false,\"error\":\"empty snapshot\"}", timeout.Token).ConfigureAwait(false);
                    return;
                }
                bool first = snapshot.TrySetResult(Encoding.UTF8.GetString(request.Body));
                await RespondAsync(stream, first ? 200 : 409, first ? "{\"ok\":true}" : "{\"ok\":false,\"error\":\"snapshot already received\"}", timeout.Token).ConfigureAwait(false);
                return;
            }
            await RespondAsync(stream, 404, "{\"ok\":false,\"error\":\"not found\"}", timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { }
        catch (IOException) { }
        catch (SocketException) { }
        finally { client.Dispose(); }
    }

    private sealed record Request(string Method,string Path,string? RequestId,byte[] Body);

    private static Request MakeRequest(string method,string target,byte[] body)
    {
        var parts=target.Split('?',2);
        string? id=null;
        if(parts.Length==2)
        {
            var keys=parts[1].Split('&',StringSplitOptions.RemoveEmptyEntries).Select(p=>p.Split('=',2))
                .Where(p=>p.Length==2&&p[0]=="requestId").ToArray();
            if(keys.Length==1)id=keys[0][1];
        }
        return new(method.ToUpperInvariant(),parts[0],id,body);
    }

    private static async Task<Request?> ReadRequestAsync(NetworkStream stream, CancellationToken token)
    {
        using MemoryStream headerBytes = new();
        byte[] buffer = new byte[4096];
        int headerEnd = -1;
        while (headerEnd < 0)
        {
            int read = await stream.ReadAsync(buffer, token).ConfigureAwait(false);
            if (read <= 0) return null;
            headerBytes.Write(buffer, 0, read);
            if (headerBytes.Length > 65536) return null;
            byte[] data = headerBytes.GetBuffer();
            int length = (int)headerBytes.Length;
            for (int index = Math.Max(0, length - read - 3); index + 3 < length; index++)
                if (data[index] == 13 && data[index + 1] == 10 && data[index + 2] == 13 && data[index + 3] == 10) { headerEnd = index; break; }
        }
        byte[] all = headerBytes.ToArray();
        string header = Encoding.ASCII.GetString(all, 0, headerEnd);
        string[] lines = header.Split("\r\n");
        string[] requestLine = lines[0].Split(' ');
        if (requestLine.Length < 2) return null;
        int contentLength = 0;
        bool chunked = false;
        foreach (string line in lines.Skip(1))
        {
            int colon = line.IndexOf(':');
            if (colon <= 0) continue;
            string name = line[..colon].Trim();
            string value = line[(colon + 1)..].Trim();
            if (name.Equals("Content-Length", StringComparison.OrdinalIgnoreCase) && int.TryParse(value, out int length)) contentLength = length;
            if (name.Equals("Transfer-Encoding", StringComparison.OrdinalIgnoreCase) && value.Contains("chunked", StringComparison.OrdinalIgnoreCase)) chunked = true;
        }
        if (contentLength is < 0 or > 8 * 1024 * 1024) return null;
        int start = headerEnd + 4;
        if (chunked)
        {
            byte[]? chunkedBody = await ReadChunkedBodyAsync(stream, all, start, token).ConfigureAwait(false);
            if (chunkedBody is null) return null;
            return MakeRequest(requestLine[0],requestLine[1],chunkedBody);
        }
        byte[] body = new byte[contentLength];
        int available = Math.Min(all.Length - start, contentLength);
        if (available > 0) Buffer.BlockCopy(all, start, body, 0, available);
        int offset = available;
        while (offset < contentLength)
        {
            int read = await stream.ReadAsync(body.AsMemory(offset, contentLength - offset), token).ConfigureAwait(false);
            if (read <= 0) return null;
            offset += read;
        }
        return MakeRequest(requestLine[0],requestLine[1],body);
    }

    // Chromium/Electron's fetch (used by EasyEDA's sys_ClientUrl.request) sends string bodies with
    // Transfer-Encoding: chunked even for small JSON/text payloads.
    private static async Task<byte[]?> ReadChunkedBodyAsync(NetworkStream stream, byte[] initial, int start, CancellationToken token)
    {
        using MemoryStream raw = new();
        raw.Write(initial, start, initial.Length - start);
        byte[] buffer = new byte[4096];
        async Task<bool> EnsureAsync(int required)
        {
            while (raw.Length < required)
            {
                int read = await stream.ReadAsync(buffer, token).ConfigureAwait(false);
                if (read <= 0) return false;
                raw.Write(buffer, 0, read);
                if (raw.Length > 8 * 1024 * 1024 + 65536) return false;
            }
            return true;
        }
        int position = 0;
        using MemoryStream body = new();
        while (true)
        {
            int lineEnd = -1;
            while (lineEnd < 0)
            {
                byte[] data = raw.GetBuffer();
                int length = (int)raw.Length;
                for (int index = position; index + 1 < length; index++)
                    if (data[index] == 13 && data[index + 1] == 10) { lineEnd = index; break; }
                if (lineEnd < 0 && !await EnsureAsync((int)raw.Length + 2).ConfigureAwait(false)) return null;
            }
            string line = Encoding.ASCII.GetString(raw.GetBuffer(), position, lineEnd - position).Trim();
            position = lineEnd + 2;
            string sizeText = line.Split(';')[0].Trim();
            if (!int.TryParse(sizeText, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int size)
                || size < 0 || size > 8 * 1024 * 1024 || body.Length + size > 8 * 1024 * 1024) return null;
            if (size == 0) return body.ToArray();
            if (!await EnsureAsync(position + size + 2).ConfigureAwait(false)) return null;
            body.Write(raw.GetBuffer(), position, size);
            position += size;
            byte[] chunkData = raw.GetBuffer();
            if (chunkData[position] != 13 || chunkData[position + 1] != 10) return null;
            position += 2;
        }
    }

    private static async Task RespondAsync(NetworkStream stream, int status, string body, CancellationToken token)
    {
        byte[] payload = Encoding.UTF8.GetBytes(body);
        string reason = status switch { 200 => "OK", 204 => "No Content", 400 => "Bad Request", 403=>"Forbidden",404 => "Not Found", 409 => "Conflict", _ => "Error" };
        string head = $"HTTP/1.1 {status} {reason}\r\nContent-Type: application/json; charset=utf-8\r\nContent-Length: {payload.Length}\r\n"
            + "Access-Control-Allow-Origin: *\r\nAccess-Control-Allow-Headers: content-type\r\nAccess-Control-Allow-Methods: GET, POST, OPTIONS\r\n"
            + "Cache-Control: no-store\r\nConnection: close\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(head), token).ConfigureAwait(false);
        if (payload.Length > 0) await stream.WriteAsync(payload, token).ConfigureAwait(false);
        await stream.FlushAsync(token).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        cancellation?.Cancel();
        listener?.Stop();
        if (acceptLoop is not null)
        {
            try { await acceptLoop.ConfigureAwait(false); } catch { }
        }
        cancellation?.Dispose();
        listener = null;
        snapshot.TrySetCanceled();
    }
}
