using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Hosting;
using SplitRoute.Core;

namespace SplitRoute.Service;

public sealed class IpcServer : BackgroundService
{
    private readonly RouteEngine _engine;
    private readonly AppPaths _paths;
    private readonly FileLogger _log;

    public IpcServer(RouteEngine engine, AppPaths paths)
    {
        _engine = engine;
        _paths = paths;
        _log = engine.Log;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _paths.EnsureDataDir();
        EnsureToken();
        var listener = new TcpListener(IPAddress.Loopback, IpcProtocol.Port);
        try
        {
            listener.Start();
            _log.Info($"IPC listening on 127.0.0.1:{IpcProtocol.Port}");
        }
        catch (Exception ex)
        {
            _log.Error($"IPC listen failed: {ex.Message}");
            return;
        }

        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                TcpClient client;
                try { client = await listener.AcceptTcpClientAsync(stoppingToken); }
                catch (OperationCanceledException) { break; }
                _ = Task.Run(() => HandleClientAsync(client, stoppingToken), stoppingToken);
            }
        }
        finally
        {
            try { listener.Stop(); } catch { }
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken ct)
    {
        using (client)
        {
            client.ReceiveTimeout = 5000;
            client.SendTimeout = 5000;
            try
            {
                await using var stream = client.GetStream();
                using var reader = new StreamReader(stream, Encoding.UTF8, false, 8192, leaveOpen: true);
                using var writer = new StreamWriter(stream, new UTF8Encoding(false), 8192, leaveOpen: true) { AutoFlush = true };
                var line = await reader.ReadLineAsync(ct);
                if (string.IsNullOrWhiteSpace(line)) return;
                var request = JsonSerializer.Deserialize<IpcRequest>(line, JsonDefaults.Compact);
                var response = await DispatchAsync(request, ct);
                await writer.WriteLineAsync(JsonSerializer.Serialize(response, JsonDefaults.Compact));
            }
            catch (Exception ex)
            {
                _log.Warn("IPC client error: " + ex.Message);
            }
        }
    }

    private async Task<IpcResponse> DispatchAsync(IpcRequest? request, CancellationToken ct)
    {
        if (request == null) return Fail("Bad request");
        var expected = ReadToken();
        if (!string.Equals(request.Token, expected, StringComparison.Ordinal))
            return Fail("Unauthorized");

        try
        {
            switch (request.Command.ToLowerInvariant())
            {
                case "status":
                case "ping":
                    return Ok();
                case "enable":
                    _engine.SetEnabled(true);
                    return Ok("Bypass enabled");
                case "disable":
                    _engine.SetEnabled(false);
                    return Ok("Bypass disabled");
                case "refresh":
                    _engine.RequestRefresh();
                    return Ok("Refresh diminta");
                case "getconfig":
                    return new IpcResponse { Ok = true, Config = _engine.GetConfig(), Status = _engine.GetStatus() };
                case "setconfig":
                    if (request.Payload is null) return Fail("Payload config kosong");
                    var cfg = request.Payload.Value.Deserialize<AppConfig>(JsonDefaults.Options);
                    if (cfg == null) return Fail("Invalid config");
                    _engine.SaveConfig(cfg);
                    return Ok("Settings saved");
                case "logs":
                    return new IpcResponse { Ok = true, Logs = _engine.GetLogs(600), Status = _engine.GetStatus() };
                case "selftest":
                    var test = await _engine.SelfTestAsync();
                    return new IpcResponse { Ok = test.Ok, Message = test.Message, Status = _engine.GetStatus(), Error = test.Ok ? null : test.Message };
                case "preflight":
                    var report = await _engine.PreflightAsync(ct);
                    return new IpcResponse { Ok = true, Message = report, Status = _engine.GetStatus() };
                default:
                    return Fail("Unknown command");
            }
        }
        catch (Exception ex)
        {
            _log.Error($"IPC {request.Command} failed: {ex.Message}");
            return Fail(ex.Message);
        }
    }

    private IpcResponse Ok(string? message = null) => new()
    {
        Ok = true,
        Message = message,
        Status = _engine.GetStatus()
    };

    private static IpcResponse Fail(string error) => new() { Ok = false, Error = error };

    private void EnsureToken()
    {
        try
        {
            // Rotate on every service start; the GUI reads the current token.
            File.WriteAllText(_paths.TokenPath, Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant());
        }
        catch (Exception ex) { _log.Warn("Token write failed: " + ex.Message); }
    }

    private string ReadToken()
    {
        try { return File.ReadAllText(_paths.TokenPath).Trim(); }
        catch { return ""; }
    }
}

