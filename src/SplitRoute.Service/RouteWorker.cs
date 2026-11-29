using Microsoft.Extensions.Hosting;
using SplitRoute.Core;

namespace SplitRoute.Service;

public sealed class RouteWorker : BackgroundService
{
    private readonly RouteEngine _engine;
    private readonly FileLogger _log;

    public RouteWorker(RouteEngine engine)
    {
        _engine = engine;
        _log = engine.Log;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _log.Info($"Service started pid={Environment.ProcessId}");
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await _engine.TickAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _log.Error("Tick failed: " + ex.Message);
            }

            var cfg = _engine.GetConfig();
            var delay = Math.Clamp(cfg.PollIntervalMs, 250, 5000);
            try { await Task.Delay(delay, stoppingToken); }
            catch (OperationCanceledException) { break; }
        }
        _engine.SaveState();
        _log.Info("Service stopped");
    }
}
