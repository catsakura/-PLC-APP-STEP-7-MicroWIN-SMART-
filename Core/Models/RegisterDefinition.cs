using PlcRegisterTool.Core.Services;

namespace PlcRegisterTool.Core.Models;

public sealed record RegisterDefinition(
    Guid Id,
    string Name,
    string Address,
    PlcDataType DataType,
    bool WriteEnabled,
    string Group,
    int SortOrder,
    DateTimeOffset CreatedAt)
{
    public static RegisterDefinition Create(string name, string address, PlcDataType dataType, bool? writeEnabled = null, string group = "")
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("寄存器名称不能为空。", nameof(name));
        var parsed = PlcAddress.Parse(address);
        parsed.WidthFor(dataType);
        ValidateRange(parsed, dataType);
        var canWrite = parsed.Area switch
        {
            PlcArea.AnalogInput or PlcArea.Input => false,
            PlcArea.Output => writeEnabled ?? false,
            _ => writeEnabled ?? true
        };
        return new(Guid.NewGuid(), name.Trim(), parsed.FormatAt(parsed.ByteOffset), dataType, canWrite, group.Trim(), 0, DateTimeOffset.UtcNow);
    }

    public bool IsWritable => PlcAddress.Parse(Address).Area switch
    {
        PlcArea.AnalogInput or PlcArea.Input => false,
        PlcArea.Output => WriteEnabled,
        _ => WriteEnabled
    };

    private static void ValidateRange(PlcAddress address, PlcDataType type)
    {
        var maxByte = address.Area switch
        {
            PlcArea.Variable => 102399,
            PlcArea.Memory => 63,
            PlcArea.AnalogInput => 531,
            PlcArea.Input or PlcArea.Output => 72,
            _ => -1
        };
        var end = checked(address.ByteOffset + (address.IsBit ? 0 : PlcDataCodec.WidthOf(type) - 1));
        if (address.ByteOffset < 0 || end > maxByte)
            throw new ArgumentOutOfRangeException(nameof(address), $"{address.Prefix} 地址超出当前支持范围（字节 0 到 {maxByte}）。");
    }
}

public sealed record PlcConnectionSettings(string IpAddress = "192.168.1.3", int Port = 102, short Rack = 0, short Slot = 1, int PollIntervalMilliseconds = 500);

public sealed record AppConfiguration(
    int Version,
    PlcConnectionSettings Connection,
    IReadOnlyList<RegisterDefinition> Registers,
    IReadOnlyList<RegisterDefinition> IoPoints)
{
    public static AppConfiguration Empty { get; } = new(1, new(), [], []);
}
