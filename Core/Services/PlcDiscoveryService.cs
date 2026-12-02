using System.Collections.Concurrent;
using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using PlcRegisterTool.Core.Models;
using S7.Net;

namespace PlcRegisterTool.Core.Services;

public sealed record DiscoveryProbeResult(bool TcpOpen, bool S7HandshakeSucceeded);
public sealed record DiscoveryCandidate(string IpAddress, bool Verified, string Status);
public sealed record DiscoveryProgress(int Probed, int Total, int TcpOpen, int Handshakes);

public interface IPlcDiscoveryProbe
{
    Task<DiscoveryProbeResult> ProbeAsync(string ipAddress, WifiSubnet subnet,
        PlcConnectionSettings settings, CancellationToken cancellationToken);
}

public sealed class S7PlcDiscoveryProbe : IPlcDiscoveryProbe
{
    public async Task<DiscoveryProbeResult> ProbeAsync(string ipAddress, WifiSubnet subnet,
        PlcConnectionSettings settings, CancellationToken cancellationToken)
    {
        using var client = new TcpClient();
        try
        {
            client.Client.Bind(new IPEndPoint(IPAddress.Parse(subnet.IpAddress), 0));
            await client.ConnectAsync(IPAddress.Parse(ipAddress), settings.Port, cancellationToken)
                .AsTask().WaitAsync(TimeSpan.FromMilliseconds(600), cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception)
        {
            return new(false, false);
        }

        client.Close();
        using var plc = new Plc(CpuType.S7200Smart, ipAddress, settings.Port, settings.Rack, settings.Slot)
        {
            ReadTimeout = 1500,
            WriteTimeout = 1500
        };
        try
        {
            await plc.OpenAsync(cancellationToken).WaitAsync(TimeSpan.FromSeconds(2), cancellationToken);
            return new(true, plc.IsConnected);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception)
        {
            return new(true, false);
        }
    }
}

public sealed class PlcDiscoveryService(IPlcDiscoveryProbe probe)
{
    public async Task<IReadOnlyList<DiscoveryCandidate>> ScanAsync(WifiSubnet subnet,
        PlcConnectionSettings settings, IProgress<DiscoveryProgress>? progress, CancellationToken cancellationToken)
    {
        var scope = subnet.CreateScanScope();
        var results = new ConcurrentBag<DiscoveryCandidate>();
        var probed = 0;
        var open = 0;
        var handshakes = 0;
        using var gate = new SemaphoreSlim(4, 4);
        var tasks = scope.Candidates.Select(async ip =>
        {
            await gate.WaitAsync(cancellationToken);
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                var response = await probe.ProbeAsync(ip, subnet, settings, cancellationToken);
                if (response.TcpOpen)
                {
                    Interlocked.Increment(ref open);
                    if (response.S7HandshakeSucceeded)
                    {
                        Interlocked.Increment(ref handshakes);
                        results.Add(new(ip, true, "S7 握手成功 · 型号未验证"));
                    }
                    else results.Add(new(ip, false, "TCP 开放 · S7 握手失败"));
                }
            }
            finally
            {
                gate.Release();
                progress?.Report(new(Interlocked.Increment(ref probed), scope.Candidates.Count,
                    Volatile.Read(ref open), Volatile.Read(ref handshakes)));
            }
        }).ToArray();

        await Task.WhenAll(tasks);
        return results.OrderByDescending(x => x.Verified)
            .ThenBy(x => BinaryPrimitives.ReadUInt32BigEndian(IPAddress.Parse(x.IpAddress).GetAddressBytes()))
            .ToArray();
    }
}
