using System.Globalization;
using PlcRegisterTool.Core.Models;

namespace PlcRegisterTool.Core.Services;

public static class RegisterValueConverter
{
    public static bool TryConvert(string input, PlcDataType sourceType, PlcDataType targetType,
        out string converted, out string error)
    {
        converted = input;
        error = string.Empty;
        if (sourceType == targetType)
            return true;

        if (PlcDataCodec.WidthOf(sourceType) == PlcDataCodec.WidthOf(targetType) &&
            IsInteger(sourceType) && IsInteger(targetType) &&
            PlcDataCodec.TryEncode(input, sourceType, out var originalBits, out _))
        {
            converted = PlcDataCodec.Decode(originalBits, targetType);
            return true;
        }

        if (!TryReadNumeric(input, sourceType, out var numeric))
        {
            error = $"无法将 {sourceType} 值“{input}”转换为 {targetType}。";
            return false;
        }

        if (targetType == PlcDataType.Real)
        {
            if (!float.TryParse(numeric.ToString(CultureInfo.InvariantCulture), NumberStyles.Float,
                    CultureInfo.InvariantCulture, out var real) || !float.IsFinite(real))
            {
                error = "目标 REAL 超出可表示范围。";
                return false;
            }
            converted = real.ToString("R", CultureInfo.InvariantCulture);
            return true;
        }

        if (decimal.Truncate(numeric) != numeric)
        {
            error = "整数类型不能保留小数部分，未执行转换。";
            return false;
        }

        var numericText = numeric.ToString(CultureInfo.InvariantCulture);
        if (!PlcDataCodec.TryEncode(numericText, targetType, out _, out error))
            return false;
        converted = numericText;
        return true;
    }

    private static bool TryReadNumeric(string input, PlcDataType type, out decimal value)
    {
        value = 0;
        return type switch
        {
            PlcDataType.Real => float.TryParse(input, NumberStyles.Float, CultureInfo.InvariantCulture, out var real) &&
                                float.IsFinite(real) && TryDecimal((double)real, out value),
            PlcDataType.Byte => decimal.TryParse(input, NumberStyles.Integer, CultureInfo.InvariantCulture, out value),
            PlcDataType.SByte => decimal.TryParse(input, NumberStyles.Integer, CultureInfo.InvariantCulture, out value),
            PlcDataType.Word or PlcDataType.Int or PlcDataType.UInt or PlcDataType.DWord or PlcDataType.DInt or
                PlcDataType.UDInt or PlcDataType.LInt or PlcDataType.ULInt => decimal.TryParse(input, NumberStyles.Integer, CultureInfo.InvariantCulture, out value),
            _ => false
        };
    }

    private static bool TryDecimal(double number, out decimal value)
    {
        try { value = (decimal)number; return true; }
        catch (OverflowException) { value = 0; return false; }
    }

    private static bool IsInteger(PlcDataType type) => type != PlcDataType.Real;
}
