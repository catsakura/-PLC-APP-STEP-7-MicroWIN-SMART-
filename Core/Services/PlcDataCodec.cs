using System.Buffers.Binary;
using System.Globalization;
using PlcRegisterTool.Core.Models;

namespace PlcRegisterTool.Core.Services;

public static class PlcDataCodec
{
    public static int WidthOf(PlcDataType type) => type switch
    {
        PlcDataType.Bool => 1,
        PlcDataType.Byte or PlcDataType.SByte => 1,
        PlcDataType.Word or PlcDataType.Int or PlcDataType.UInt => 2,
        PlcDataType.DWord or PlcDataType.DInt or PlcDataType.UDInt or PlcDataType.Real => 4,
        PlcDataType.LInt or PlcDataType.ULInt => 8,
        _ => throw new ArgumentOutOfRangeException(nameof(type))
    };

    public static string Decode(ReadOnlySpan<byte> bytes, PlcDataType type)
    {
        if (bytes.Length != WidthOf(type))
            throw new ArgumentException("原始数据长度与所选数据类型不一致。", nameof(bytes));

        return type switch
        {
            PlcDataType.Bool => bytes[0] == 0 ? "FALSE" : "TRUE",
            PlcDataType.Byte => bytes[0].ToString(CultureInfo.InvariantCulture),
            PlcDataType.SByte => unchecked((sbyte)bytes[0]).ToString(CultureInfo.InvariantCulture),
            PlcDataType.Word => BinaryPrimitives.ReadUInt16BigEndian(bytes).ToString(CultureInfo.InvariantCulture),
            PlcDataType.Int => BinaryPrimitives.ReadInt16BigEndian(bytes).ToString(CultureInfo.InvariantCulture),
            PlcDataType.UInt => BinaryPrimitives.ReadUInt16BigEndian(bytes).ToString(CultureInfo.InvariantCulture),
            PlcDataType.DWord => BinaryPrimitives.ReadUInt32BigEndian(bytes).ToString(CultureInfo.InvariantCulture),
            PlcDataType.DInt => BinaryPrimitives.ReadInt32BigEndian(bytes).ToString(CultureInfo.InvariantCulture),
            PlcDataType.UDInt => BinaryPrimitives.ReadUInt32BigEndian(bytes).ToString(CultureInfo.InvariantCulture),
            PlcDataType.Real => BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32BigEndian(bytes)).ToString("R", CultureInfo.InvariantCulture),
            PlcDataType.LInt => BinaryPrimitives.ReadInt64BigEndian(bytes).ToString(CultureInfo.InvariantCulture),
            PlcDataType.ULInt => BinaryPrimitives.ReadUInt64BigEndian(bytes).ToString(CultureInfo.InvariantCulture),
            _ => throw new ArgumentOutOfRangeException(nameof(type))
        };
    }

    public static bool TryEncode(string text, PlcDataType type, out byte[] bytes, out string error)
    {
        bytes = [];
        error = "输入值无效或超出所选数据类型范围。";
        try
        {
            bytes = type switch
            {
                PlcDataType.Bool => ParseBool(text),
                PlcDataType.Byte => [byte.Parse(text, NumberStyles.Integer, CultureInfo.InvariantCulture)],
                PlcDataType.SByte => [unchecked((byte)sbyte.Parse(text, NumberStyles.Integer, CultureInfo.InvariantCulture))],
                PlcDataType.Word => U16(ushort.Parse(text, NumberStyles.Integer, CultureInfo.InvariantCulture)),
                PlcDataType.Int => I16(short.Parse(text, NumberStyles.Integer, CultureInfo.InvariantCulture)),
                PlcDataType.UInt => U16(ushort.Parse(text, NumberStyles.Integer, CultureInfo.InvariantCulture)),
                PlcDataType.DWord => U32(uint.Parse(text, NumberStyles.Integer, CultureInfo.InvariantCulture)),
                PlcDataType.DInt => I32(int.Parse(text, NumberStyles.Integer, CultureInfo.InvariantCulture)),
                PlcDataType.UDInt => U32(uint.Parse(text, NumberStyles.Integer, CultureInfo.InvariantCulture)),
                PlcDataType.Real => EncodeReal(text),
                PlcDataType.LInt => I64(long.Parse(text, NumberStyles.Integer, CultureInfo.InvariantCulture)),
                PlcDataType.ULInt => U64(ulong.Parse(text, NumberStyles.Integer, CultureInfo.InvariantCulture)),
                _ => throw new ArgumentOutOfRangeException(nameof(type))
            };
            error = string.Empty;
            return true;
        }
        catch (Exception ex) when (ex is FormatException or OverflowException or ArgumentException)
        {
            bytes = [];
            error = $"{type} 输入值无效或超出范围。";
            return false;
        }
    }

    public static string FormatSignedUnsignedPair(ReadOnlySpan<byte> bytes, int width)
    {
        return width switch
        {
            4 => $"DINT {Decode(bytes, PlcDataType.DInt)}  /  UDINT {Decode(bytes, PlcDataType.UDInt)}",
            8 => $"LINT {Decode(bytes, PlcDataType.LInt)}  /  ULINT {Decode(bytes, PlcDataType.ULInt)}",
            _ => throw new ArgumentOutOfRangeException(nameof(width), "有符号/无符号对照只适用于 32 位及以上整数。")
        };
    }

    private static byte[] ParseBool(string text) => text.Trim().ToUpperInvariant() switch
    {
        "1" or "TRUE" or "ON" => [1],
        "0" or "FALSE" or "OFF" => [0],
        _ => throw new FormatException()
    };

    private static byte[] EncodeReal(string text)
    {
        var value = float.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);
        if (!float.IsFinite(value))
            throw new ArgumentOutOfRangeException(nameof(text));
        return U32(unchecked((uint)BitConverter.SingleToInt32Bits(value)));
    }

    private static byte[] U16(ushort value) { var bytes = new byte[2]; BinaryPrimitives.WriteUInt16BigEndian(bytes, value); return bytes; }
    private static byte[] I16(short value) { var bytes = new byte[2]; BinaryPrimitives.WriteInt16BigEndian(bytes, value); return bytes; }
    private static byte[] U32(uint value) { var bytes = new byte[4]; BinaryPrimitives.WriteUInt32BigEndian(bytes, value); return bytes; }
    private static byte[] I32(int value) { var bytes = new byte[4]; BinaryPrimitives.WriteInt32BigEndian(bytes, value); return bytes; }
    private static byte[] U64(ulong value) { var bytes = new byte[8]; BinaryPrimitives.WriteUInt64BigEndian(bytes, value); return bytes; }
    private static byte[] I64(long value) { var bytes = new byte[8]; BinaryPrimitives.WriteInt64BigEndian(bytes, value); return bytes; }
}
