using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using SplitRoute.Core;

namespace SplitRoute.App;

public sealed class IpcClient
{
    private static int Port => IpcDefaults.Port;
    private readonly AppPaths _paths;

    public IpcClient(AppPaths paths) => _paths = paths;

    public async Task<IpcResponse> SendAsync(string command, object? payload = null, int timeoutMs = 2500)
    {
        var token = ReadToken();
        if (string.IsNullOrWhiteSpace(token))
            throw new InvalidOperationException("Service is not running (IPC token missing).");

        using var client = new TcpClient();
        using var cts = new CancellationTokenSource(timeoutMs);
        await client.ConnectAsync(IPAddress.Loopback, Port, cts.Token);
        await using var stream = client.GetStream();
        using var reader = new StreamReader(stream, Encoding.UTF8, false, 8192, leaveOpen: true);
        using var writer = new StreamWriter(stream, new UTF8Encoding(false), 8192, leaveOpen: true) { AutoFlush = true };

        JsonElement? element = null;
        if (payload != null)
        {
            var json = JsonSerializer.Serialize(payload, JsonDefaults.Options);
            element = JsonSerializer.Deserialize<JsonElement>(json);
        }

        var request = new IpcRequest { Token = token, Command = command, Payload = element };
        await writer.WriteLineAsync(JsonSerializer.Serialize(request, JsonDefaults.Compact));
        var line = await reader.ReadLineAsync(cts.Token);
        if (string.IsNullOrWhiteSpace(line)) throw new InvalidOperationException("Service did not respond.");
        var response = JsonSerializer.Deserialize<IpcResponse>(line, JsonDefaults.Compact);
        return response ?? throw new InvalidOperationException("Invalid service response.");
    }

    private string ReadToken()
    {
        try { return File.Exists(_paths.TokenPath) ? File.ReadAllText(_paths.TokenPath).Trim() : ""; }
        catch { return ""; }
    }
}

