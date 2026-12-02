using PlcRegisterTool.Core.Services;

namespace PlcRegisterTool.Core.Models;

public static class PlcAddressRules
{
    public static IReadOnlyList<string> Generate(string startAddress, PlcDataType type, int count)
    {
        if (count is < 1 or > 2000)
            throw new ArgumentOutOfRangeException(nameof(count), "批量数量须为 1 到 2000。 ");

        var start = PlcAddress.Parse(startAddress);
        var width = start.WidthFor(type);
        var result = new List<string>(count);
        for (var index = 0; index < count; index++)
        {
            var next = start.IsBit
                ? start.ByteOffset + (start.BitOffset!.Value + index) / 8
                : checked(start.ByteOffset + index * width);
            var bit = start.IsBit ? (start.BitOffset!.Value + index) % 8 : (int?)null;
            var generated = start.FormatAt(next, bit);
            RegisterDefinition.Create("预览", generated, type, false);
            result.Add(generated);
        }

        return result;
    }

    public static IEnumerable<RegisterDefinition> SortByAddress(IEnumerable<RegisterDefinition> items) =>
        items.Select(item => (Item: item, Address: PlcAddress.Parse(item.Address)))
            .OrderBy(x => x.Address.Area)
            .ThenBy(x => x.Address.Prefix, StringComparer.Ordinal)
            .ThenBy(x => x.Address.ByteOffset)
            .ThenBy(x => x.Address.BitOffset ?? -1)
            .ThenBy(x => x.Item.SortOrder)
            .Select(x => x.Item);

    public static bool HasExactDuplicate(IEnumerable<RegisterDefinition> items, RegisterDefinition candidate) =>
        items.Any(x => x.Id != candidate.Id &&
                       PlcAddress.Parse(x.Address).FormatAt(PlcAddress.Parse(x.Address).ByteOffset) ==
                       PlcAddress.Parse(candidate.Address).FormatAt(PlcAddress.Parse(candidate.Address).ByteOffset) &&
                       x.DataType == candidate.DataType);
}
