namespace PlcRegisterTool.Core.Models;

public enum PlcTransportArea
{
    DataBlock,
    Memory,
    Input,
    Output
}

public sealed record PlcAccess(PlcTransportArea TransportArea, int DataBlockNumber, int ByteOffset, int? BitOffset, int Width, bool ReadOnly);

public static class PlcAccessMapper
{
    public static PlcAccess Map(PlcAddress address, PlcDataType dataType)
    {
        var width = address.WidthFor(dataType);
        if (address.Area == PlcArea.AnalogInput)
            throw new NotSupportedException("AIW 与 I 过程映像不是同一地址区；当前 S7netplus 版本未提供可验证的 AIW 读接口。");
        return address.Area switch
        {
            PlcArea.Variable => new(PlcTransportArea.DataBlock, 1, address.ByteOffset, address.BitOffset, width, false),
            PlcArea.Memory => new(PlcTransportArea.Memory, 0, address.ByteOffset, address.BitOffset, width, false),
            PlcArea.Input => new(PlcTransportArea.Input, 0, address.ByteOffset, address.BitOffset, width, true),
            PlcArea.Output => new(PlcTransportArea.Output, 0, address.ByteOffset, address.BitOffset, width, false),
            _ => throw new ArgumentOutOfRangeException(nameof(address))
        };
    }
}
