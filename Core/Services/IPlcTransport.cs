using PlcRegisterTool.Core.Models;

namespace PlcRegisterTool.Core.Services;

public interface IPlcTransport : IDisposable
{
    Task ConnectAsync(PlcConnectionSettings settings, CancellationToken cancellationToken);
    Task<byte[]> ReadAsync(PlcAccess access, CancellationToken cancellationToken);
    Task WriteAsync(PlcAccess access, ReadOnlyMemory<byte> data, CancellationToken cancellationToken);
    void Disconnect();
}
