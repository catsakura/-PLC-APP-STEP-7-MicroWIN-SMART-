using System.Globalization;
using System.Text.RegularExpressions;
using PlcRegisterTool.Core.Services;

namespace PlcRegisterTool.Core.Models;

public enum PlcArea
{
    Variable,
    Memory,
    AnalogInput,
    Input,
    Output
}

public enum PlcDataType
{
    Bool,
    Byte,
    SByte,
    Word,
    Int,
    UInt,
    DWord,
    DInt,
    UDInt,
    Real,
    LInt,
    ULInt
}

public sealed record PlcAddress(PlcArea Area, int ByteOffset, int? BitOffset, string Prefix)
{
    private static readonly Regex BitAddress = new(@"^(?<area>[VMQI])(?<byte>[0-9]+)\.(?<bit>[0-7])$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex WordAddress = new("^(?<area>AIW|VB|VW|VD|MB|MD)(?<byte>[0-9]+)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public bool IsBit => BitOffset.HasValue;

    public static PlcAddress Parse(string text)
    {
        if (!TryParse(text, out var address, out var error))
            throw new FormatException(error);
        return address!;
    }

    public static bool TryParse(string? text, out PlcAddress? address, out string error)
    {
        address = null;
        error = "请输入有效地址，例如 V0.0、VB0、VW0、VD0、M0.0、MB0、MD0、AIW0、I0.0 或 Q0.0。";
        if (string.IsNullOrWhiteSpace(text))
            return false;

        var input = text.Trim();
        var bitMatch = BitAddress.Match(input);
        if (bitMatch.Success)
        {
            if (!int.TryParse(bitMatch.Groups["byte"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var byteOffset))
            {
                error = "地址字节号超出支持范围。";
                return false;
            }

            var prefix = bitMatch.Groups["area"].Value.ToUpperInvariant();
            address = new(ParseBitArea(prefix), byteOffset, int.Parse(bitMatch.Groups["bit"].Value, CultureInfo.InvariantCulture), prefix);
            return true;
        }

        var wordMatch = WordAddress.Match(input);
        if (!wordMatch.Success)
            return false;

        if (!int.TryParse(wordMatch.Groups["byte"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var offset))
        {
            error = "地址字节号超出支持范围。";
            return false;
        }

        var wordPrefix = wordMatch.Groups["area"].Value.ToUpperInvariant();
        var area = wordPrefix switch
        {
            "VB" or "VW" or "VD" => PlcArea.Variable,
            "MB" or "MD" => PlcArea.Memory,
            "AIW" => PlcArea.AnalogInput,
            _ => throw new InvalidOperationException("Unsupported address prefix.")
        };
        address = new(area, offset, null, wordPrefix);
        return true;
    }

    public int WidthFor(PlcDataType type)
    {
        if (IsBit)
            return type == PlcDataType.Bool ? 1 : throw new ArgumentException("位地址只能使用 BOOL。", nameof(type));

        if (type == PlcDataType.Bool)
            throw new ArgumentException("BOOL 必须使用带位号的地址。", nameof(type));

        var expectedPrefixWidth = Prefix switch
        {
            "VB" or "MB" => 1,
            "VW" or "AIW" => 2,
            "VD" or "MD" => 4,
            _ => throw new ArgumentException("当前地址不能用于数值类型。", nameof(type))
        };
        var width = PlcDataCodec.WidthOf(type);
        if (Area == PlcArea.AnalogInput && width != 2)
            throw new ArgumentException("AIW 是 16 位模拟量输入地址，只支持 16 位整数类型。", nameof(type));
        if (Area == PlcArea.AnalogInput && type is not (PlcDataType.Word or PlcDataType.Int or PlcDataType.UInt))
            throw new ArgumentException("AIW 仅支持 WORD、INT 或 UINT。", nameof(type));
        if (width != expectedPrefixWidth && !(expectedPrefixWidth == 4 && width == 8))
            throw new ArgumentException($"{Prefix} 地址不能承载 {type}（需要 {width} 字节）。", nameof(type));
        if (Area == PlcArea.AnalogInput && ByteOffset % 2 != 0)
            throw new ArgumentException("AIW 必须从偶数字节地址开始。", nameof(type));
        if (width == 8 && ByteOffset % 8 != 0)
            throw new ArgumentException("64 位解释必须从 8 字节对齐的 VD/MD 地址开始。", nameof(type));
        return width;
    }

    public string FormatAt(int byteOffset, int? bitOffset = null) =>
        IsBit ? $"{Prefix}{byteOffset}.{bitOffset ?? BitOffset}" : $"{Prefix}{byteOffset}";

    private static PlcArea ParseBitArea(string prefix) => prefix switch
    {
        "V" => PlcArea.Variable,
        "M" => PlcArea.Memory,
        "I" => PlcArea.Input,
        "Q" => PlcArea.Output,
        _ => throw new InvalidOperationException("Unsupported bit area.")
    };
}
