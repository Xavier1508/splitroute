using System.Net;
using System.Runtime.InteropServices;

namespace SplitRoute.Core;

public sealed class ForwardRow
{
    public string Dest { get; init; } = "";
    public string Mask { get; init; } = "";
    public string NextHop { get; init; } = "";
    public int IfIndex { get; init; }
    public int Metric { get; init; }
    public uint Proto { get; init; }
    public uint Type { get; init; }
    public bool IsHostRoute { get; init; }
}

public static class NativeRoutes
{
    [StructLayout(LayoutKind.Sequential)]
    private struct MIB_IPFORWARDROW
    {
        public uint dwForwardDest;
        public uint dwForwardMask;
        public uint dwForwardPolicy;
        public uint dwForwardNextHop;
        public uint dwForwardIfIndex;
        public uint dwForwardType;
        public uint dwForwardProto;
        public uint dwForwardAge;
        public uint dwForwardNextHopAS;
        public uint dwForwardMetric1;
        public uint dwForwardMetric2;
        public uint dwForwardMetric3;
        public uint dwForwardMetric4;
        public uint dwForwardMetric5;
    }

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern int GetIpForwardTable(IntPtr pIpForwardTable, ref int pdwSize, bool bOrder);

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern int CreateIpForwardEntry(ref MIB_IPFORWARDROW pRoute);

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern int DeleteIpForwardEntry(ref MIB_IPFORWARDROW pRoute);

    public static string FormatIp(uint value) =>
        $"{(value & 0xFF)}.{((value >> 8) & 0xFF)}.{((value >> 16) & 0xFF)}.{((value >> 24) & 0xFF)}";

    public static uint ParseIp(string text)
    {
        var bytes = IPAddress.Parse(text).GetAddressBytes();
        if (bytes.Length != 4) throw new ArgumentException("IPv4 required");
        return BitConverter.ToUInt32(bytes, 0);
    }

    public static ForwardRow[] GetForwardRows()
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var size = 0;
            var rc = GetIpForwardTable(IntPtr.Zero, ref size, true);
            if (size <= 0) throw new InvalidOperationException("GetIpForwardTable size failed rc=" + rc);
            var buffer = Marshal.AllocHGlobal(size);
            try
            {
                rc = GetIpForwardTable(buffer, ref size, true);
                if (rc == 122) continue;
                if (rc != 0) throw new InvalidOperationException("GetIpForwardTable failed rc=" + rc);
                var count = Marshal.ReadInt32(buffer);
                var rowSize = Marshal.SizeOf<MIB_IPFORWARDROW>();
                var first = IntPtr.Add(buffer, 4);
                var rows = new ForwardRow[count];
                for (var i = 0; i < count; i++)
                {
                    var raw = Marshal.PtrToStructure<MIB_IPFORWARDROW>(IntPtr.Add(first, i * rowSize));
                    rows[i] = new ForwardRow
                    {
                        Dest = FormatIp(raw.dwForwardDest),
                        Mask = FormatIp(raw.dwForwardMask),
                        NextHop = FormatIp(raw.dwForwardNextHop),
                        IfIndex = (int)raw.dwForwardIfIndex,
                        Metric = (int)raw.dwForwardMetric1,
                        Proto = raw.dwForwardProto,
                        Type = raw.dwForwardType,
                        IsHostRoute = raw.dwForwardMask == 0xFFFFFFFF
                    };
                }
                return rows;
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
        throw new InvalidOperationException("GetIpForwardTable kept returning ERROR_INSUFFICIENT_BUFFER");
    }

    public static int AddHostRoute(string destIp, string nextHop, int ifIndex, int metric)
    {
        var row = new MIB_IPFORWARDROW
        {
            dwForwardDest = ParseIp(destIp),
            dwForwardMask = 0xFFFFFFFF,
            dwForwardPolicy = 0,
            dwForwardNextHop = ParseIp(nextHop),
            dwForwardIfIndex = (uint)ifIndex,
            dwForwardType = 4,
            dwForwardProto = 3,
            dwForwardAge = 0,
            dwForwardNextHopAS = 0,
            dwForwardMetric1 = (uint)metric,
            dwForwardMetric2 = 0,
            dwForwardMetric3 = 0,
            dwForwardMetric4 = 0,
            dwForwardMetric5 = 0
        };
        return CreateIpForwardEntry(ref row);
    }

    public static int DeleteRoute(ForwardRow route)
    {
        var row = new MIB_IPFORWARDROW
        {
            dwForwardDest = ParseIp(route.Dest),
            dwForwardMask = ParseIp(route.Mask),
            dwForwardPolicy = 0,
            dwForwardNextHop = ParseIp(route.NextHop),
            dwForwardIfIndex = (uint)route.IfIndex,
            dwForwardType = route.Type,
            dwForwardProto = route.Proto,
            dwForwardAge = 0,
            dwForwardNextHopAS = 0,
            dwForwardMetric1 = (uint)route.Metric,
            dwForwardMetric2 = 0,
            dwForwardMetric3 = 0,
            dwForwardMetric4 = 0,
            dwForwardMetric5 = 0
        };
        var rc = DeleteIpForwardEntry(ref row);
        return rc == 2 ? 0 : rc;
    }

    public static Dictionary<string, ForwardRow> HostRouteMap(ForwardRow[] rows)
    {
        var map = new Dictionary<string, ForwardRow>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in rows)
            if (row.IsHostRoute) map[row.Dest] = row;
        return map;
    }
}
