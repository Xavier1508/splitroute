namespace SplitRoute.Core;

public static class IpcDefaults
{
    public static int Port
    {
        get
        {
            var value = Environment.GetEnvironmentVariable("SPLITROUTE_IPC_PORT");
            return int.TryParse(value, out var port) && port is > 0 and < 65536 ? port : 50333;
        }
    }
}
