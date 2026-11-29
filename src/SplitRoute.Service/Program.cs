using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using SplitRoute.Core;
using SplitRoute.Service;

if (args.Contains("--selftest", StringComparer.OrdinalIgnoreCase))
{
    var testPaths = new AppPaths();
    var testEngine = new RouteEngine(testPaths);
    var result = await testEngine.SelfTestAsync();
    Console.WriteLine(result.Message);
    Environment.ExitCode = result.Ok ? 0 : 3;
    return;
}

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddWindowsService(options => options.ServiceName = "SplitRoute");

var paths = new AppPaths();
builder.Services.AddSingleton(paths);
builder.Services.AddSingleton<RouteEngine>();
builder.Services.AddSingleton<IpcServer>();
builder.Services.AddHostedService<RouteWorker>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<IpcServer>());

var host = builder.Build();
await host.RunAsync();
