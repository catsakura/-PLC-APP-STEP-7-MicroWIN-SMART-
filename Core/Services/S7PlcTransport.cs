using S7.Net;
using PlcRegisterTool.Core.Models;
using S7DataType = S7.Net.DataType;

namespace PlcRegisterTool.Core.Services;

public sealed class S7PlcTransport : IPlcTransport
{
    private Plc? _plc;
    private PlcConnectionSettings? _settings;

    public async Task ConnectAsync(PlcConnectionSettings settings, CancellationToken cancellationToken)
    {
        if (_plc is { IsConnected: true } && _settings == settings)
            return;

        Disconnect();
        var plc = new Plc(CpuType.S7200Smart, settings.IpAddress, settings.Port, settings.Rack, settings.Slot)
        {
            ReadTimeout = 2000,
            WriteTimeout = 2000
        };
        _plc = plc;
        _settings = settings;
        try
        {
            await plc.OpenAsync(cancellationToken).WaitAsync(TimeSpan.FromSeconds(4), cancellationToken);
        }
        catch
        {
            Disconnect();
            throw;
        }
    }

    public async Task<byte[]> ReadAsync(PlcAccess access, CancellationToken cancellationToken)
    {
        var plc = _plc ?? throw new InvalidOperationException("PLC 尚未连接。");
        var area = ToS7Area(access.TransportArea);
        var data = await plc.ReadBytesAsync(area, access.DataBlockNumber, access.ByteOffset, access.Width, cancellationToken)
            .WaitAsync(TimeSpan.FromSeconds(4), cancellationToken);
        if (data.Length != access.Width)
            throw new System.IO.InvalidDataException($"PLC 返回 {data.Length} 字节，预期 {access.Width} 字节。");
        return data;
    }

    public async Task WriteAsync(PlcAccess access, ReadOnlyMemory<byte> data, CancellationToken cancellationToken)
    {
        if (access.ReadOnly || access.TransportArea == PlcTransportArea.Input)
            throw new InvalidOperationException("该 PLC 地址为只读区，通信层已拒绝写入。");
        if (data.Length != access.Width)
            throw new ArgumentException("写入字节数必须与地址数据宽度完全一致。", nameof(data));

        var plc = _plc ?? throw new InvalidOperationException("PLC 尚未连接。");
        var area = ToS7Area(access.TransportArea);
        if (access.BitOffset is { } bit)
        {
            if (data.Length != 1)
                throw new ArgumentException("位地址必须写入单字节布尔数据。", nameof(data));
            await plc.WriteBitAsync(area, access.DataBlockNumber, access.ByteOffset, bit, data.Span[0] != 0, cancellationToken)
                .WaitAsync(TimeSpan.FromSeconds(4), cancellationToken);
            return;
        }

        await plc.WriteBytesAsync(area, access.DataBlockNumber, access.ByteOffset, data, cancellationToken)
            .WaitAsync(TimeSpan.FromSeconds(4), cancellationToken);
    }

    public void Disconnect()
    {
        var plc = _plc;
        _plc = null;
        _settings = null;
        (plc as IDisposable)?.Dispose();
    }

    public void Dispose() => Disconnect();

    private static S7DataType ToS7Area(PlcTransportArea area) => area switch
    {
        PlcTransportArea.DataBlock => S7DataType.DataBlock,
        PlcTransportArea.Memory => S7DataType.Memory,
        PlcTransportArea.Input => S7DataType.Input,
        PlcTransportArea.Output => S7DataType.Output,
        _ => throw new ArgumentOutOfRangeException(nameof(area))
    };
}
