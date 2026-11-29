using SplitRoute.Core;

namespace SplitRoute.Service;

public static class IpcProtocol
{
    public static int Port => IpcDefaults.Port;
    public const string PipeName = "SplitRoute.IPC";
}
