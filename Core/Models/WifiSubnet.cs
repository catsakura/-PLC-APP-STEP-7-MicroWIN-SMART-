using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;

namespace PlcRegisterTool.Core.Models;

public sealed record WifiSubnet(string IpAddress, int PrefixLength)
{
    public ScanScope CreateScanScope()
    {
        if (!IPAddress.TryParse(IpAddress, out var ip) || ip.AddressFamily != AddressFamily.InterNetwork ||
            PrefixLength is < 1 or > 30)
            throw new ArgumentException("手机 Wi-Fi IPv4 或子网前缀无效，无法扫描。", nameof(IpAddress));

        var own = BinaryPrimitives.ReadUInt32BigEndian(ip.GetAddressBytes());
        var scanPrefix = Math.Max(PrefixLength, 24);
        var mask = uint.MaxValue << (32 - scanPrefix);
        var network = own & mask;
        var broadcast = network | ~mask;
        var candidates = new List<string>();
        for (var current = network + 1; current < broadcast; current++)
        {
            if (current == own) continue;
            var bytes = new byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(bytes, current);
            candidates.Add(new IPAddress(bytes).ToString());
        }

        var networkBytes = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(networkBytes, network);
        return new ScanScope($"{new IPAddress(networkBytes)}/{scanPrefix}",
            scanPrefix != PrefixLength, candidates);
    }
}

public sealed record ScanScope(string Cidr, bool LimitedTo24, IReadOnlyList<string> Candidates);
