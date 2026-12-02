using PlcRegisterTool.Core.Models;

namespace PlcRegisterTool.Core.Services;

public sealed record RegisterValue(Guid RegisterId, byte[] RawBytes, string DisplayValue, string? SignedUnsignedComparison, DateTimeOffset ReadAt);

public sealed class PlcController(IPlcTransport transport) : IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private PlcConnectionSettings? _connectedSettings;

    public async Task ConnectAsync(PlcConnectionSettings settings, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await transport.ConnectAsync(settings, cancellationToken);
            _connectedSettings = settings;
        }
        finally { _gate.Release(); }
    }

    public async Task<IReadOnlyList<RegisterValue>> ReadManyAsync(PlcConnectionSettings settings,
        IReadOnlyList<RegisterDefinition> registers, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await transport.ConnectAsync(settings, cancellationToken);
            _connectedSettings = settings;
            var items = registers.Select(register => (Register: register,
                Access: PlcAccessMapper.Map(PlcAddress.Parse(register.Address), register.DataType))).ToArray();
            var values = new Dictionary<Guid, RegisterValue>(items.Length);
            foreach (var group in items.GroupBy(x => (x.Access.TransportArea, x.Access.DataBlockNumber)))
            {
                var sorted = group.OrderBy(x => x.Access.ByteOffset).ToArray();
                var startIndex = 0;
                while (startIndex < sorted.Length)
                {
                    var first = sorted[startIndex].Access;
                    var startByte = first.ByteOffset;
                    var endExclusive = checked(startByte + first.Width);
                    var nextIndex = startIndex + 1;
                    while (nextIndex < sorted.Length)
                    {
                        var next = sorted[nextIndex].Access;
                        var nextEnd = checked(next.ByteOffset + next.Width);
                        if (next.ByteOffset > endExclusive || nextEnd - startByte > 64)
                            break;
                        endExclusive = Math.Max(endExclusive, nextEnd);
                        nextIndex++;
                    }

                    cancellationToken.ThrowIfCancellationRequested();
                    var window = first with { ByteOffset = startByte, BitOffset = null,
                        Width = endExclusive - startByte };
                    var data = await transport.ReadAsync(window, cancellationToken);
                    if (data.Length != window.Width)
                        throw new System.IO.InvalidDataException("PLC 连续读取结果长度不一致。");
                    for (var index = startIndex; index < nextIndex; index++)
                    {
                        var item = sorted[index];
                        var raw = data.AsSpan(item.Access.ByteOffset - startByte, item.Access.Width).ToArray();
                        values.Add(item.Register.Id, ToValue(item.Register, raw));
                    }
                    startIndex = nextIndex;
                }
            }
            return registers.Select(register => values[register.Id]).ToArray();
        }
        catch
        {
            transport.Disconnect();
            _connectedSettings = null;
            throw;
        }
        finally { _gate.Release(); }
    }

    public async Task<RegisterValue> WriteAsync(PlcConnectionSettings settings, RegisterDefinition register,
        string value, CancellationToken cancellationToken = default, Func<bool>? shouldWrite = null)
    {
        if (!register.IsWritable)
            throw new InvalidOperationException($"{register.Address} 为只读点位或尚未启用 Q 写入权限。");
        if (!PlcDataCodec.TryEncode(value, register.DataType, out var bytes, out var error))
            throw new ArgumentException(error, nameof(value));

        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (shouldWrite is not null && !shouldWrite())
                throw new InvalidOperationException("排队期间连接或读数已变化，取消写入。");
            await transport.ConnectAsync(settings, cancellationToken);
            _connectedSettings = settings;
            var access = PlcAccessMapper.Map(PlcAddress.Parse(register.Address), register.DataType);
            if (access.ReadOnly)
                throw new InvalidOperationException("通信层拒绝向只读 PLC 区写入。");
            if (shouldWrite is not null && !shouldWrite())
                throw new InvalidOperationException("发送前读数已过期或配置已变化，取消写入。");
            await transport.WriteAsync(access, bytes, cancellationToken);
            var readback = await transport.ReadAsync(access, cancellationToken);
            return ToValue(register, readback);
        }
        catch
        {
            transport.Disconnect();
            _connectedSettings = null;
            throw;
        }
        finally { _gate.Release(); }
    }

    public async Task TestConnectionAsync(PlcConnectionSettings settings, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await transport.ConnectAsync(settings, cancellationToken);
            _connectedSettings = settings;
        }
        catch
        {
            transport.Disconnect();
            _connectedSettings = null;
            throw;
        }
        finally { _gate.Release(); }
    }

    public void Disconnect()
    {
        transport.Disconnect();
        _connectedSettings = null;
    }

    public void Dispose()
    {
        Disconnect();
        transport.Dispose();
        _gate.Dispose();
    }

    private static RegisterValue ToValue(RegisterDefinition register, byte[] raw)
    {
        var address = PlcAddress.Parse(register.Address);
        var display = address.BitOffset is { } bit
            ? (raw[0] & (1 << bit)) == 0 ? "FALSE" : "TRUE"
            : PlcDataCodec.Decode(raw, register.DataType);
        var pair = register.DataType switch
        {
            PlcDataType.DInt or PlcDataType.UDInt or PlcDataType.DWord => PlcDataCodec.FormatSignedUnsignedPair(raw, 4),
            PlcDataType.LInt or PlcDataType.ULInt => PlcDataCodec.FormatSignedUnsignedPair(raw, 8),
            _ => null
        };
        return new(register.Id, raw, display, pair, DateTimeOffset.UtcNow);
    }
}
