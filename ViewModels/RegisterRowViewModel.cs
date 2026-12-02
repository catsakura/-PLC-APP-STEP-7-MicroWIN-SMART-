using System.ComponentModel;
using System.Runtime.CompilerServices;
using PlcRegisterTool.Core.Models;
using PlcRegisterTool.Core.Services;

namespace PlcRegisterTool.ViewModels;

public sealed record RegisterTypeOption(PlcDataType Type, string Label);

public sealed class RegisterRowViewModel : INotifyPropertyChanged
{
    private RegisterDefinition _definition;
    private string _editValue = string.Empty;
    private string _plcValue = "—";
    private string _comparison = string.Empty;
    private string _validation = string.Empty;
    private bool _selected;
    private DateTimeOffset? _lastRead;
    private byte[] _rawBytes = [];

    public event PropertyChangedEventHandler? PropertyChanged;
    public event EventHandler? DefinitionChanged;

    public RegisterRowViewModel(RegisterDefinition definition)
    {
        _definition = definition;
        TypeOptions = BuildTypeOptions(definition);
    }

    public RegisterDefinition Definition => _definition;
    public IReadOnlyList<RegisterTypeOption> TypeOptions { get; private set; }
    public Guid Id => _definition.Id;
    public string Name => _definition.Name;
    public string Address => _definition.Address;
    public PlcDataType DataType
    {
        get => _definition.DataType;
        set
        {
            if (_definition.DataType == value)
                return;
            var old = _definition.DataType;
            var next = _definition with { DataType = value };
            try { PlcAddress.Parse(next.Address).WidthFor(value); }
            catch (ArgumentException ex)
            {
                Validation = ex.Message;
                Raise();
                return;
            }

            var source = HasPendingEdit ? EditValue : _rawBytes.Length > 0 ? PlcValue : null;
            var converted = string.Empty;
            if (source is not null && !RegisterValueConverter.TryConvert(source, old, value, out converted, out var error))
            {
                Validation = error;
                Raise(nameof(SelectedTypeOption));
                return;
            }

            var needsRead = _rawBytes.Length > 0 && _rawBytes.Length != PlcDataCodec.WidthOf(value);
            if (needsRead)
            {
                ClearRead();
            }
            else if (_rawBytes.Length > 0)
                PlcValue = DecodeRaw(_rawBytes, next);

            _definition = next;
            if (source is not null) EditValue = converted;
            Validation = needsRead ? "地址宽度已变化，请重新从 PLC 读取当前值。" : string.Empty;
            DefinitionChanged?.Invoke(this, EventArgs.Empty);
            Raise(nameof(Definition));
            Raise(nameof(DataType));
            Raise(nameof(TypeName));
            Raise(nameof(SelectedTypeOption));
            Raise(nameof(HasSignedUnsignedToggle));
            Raise(nameof(SignedSelected));
            Raise(nameof(UnsignedSelected));
            Raise(nameof(SignedLabel));
            Raise(nameof(UnsignedLabel));
            Raise(nameof(HasValidEdit));
        }
    }

    public string TypeName => DataType.ToString().ToUpperInvariant();
    public RegisterTypeOption? SelectedTypeOption
    {
        get => TypeOptions.FirstOrDefault(x => x.Type == DataType);
        set { if (value is not null) DataType = value.Type; }
    }
    public bool WriteEnabled => _definition.WriteEnabled;
    public bool IsWritable => _definition.IsWritable;
    public bool IsOutput => PlcAddress.Parse(Address).Area == PlcArea.Output;
    public bool CanConfigureWrite => PlcAddress.Parse(Address).Area is PlcArea.Variable or PlcArea.Memory or PlcArea.Output;
    public bool IsReadOnly => !IsWritable;
    public bool HasSignedUnsignedToggle => DataType is PlcDataType.DInt or PlcDataType.UDInt or PlcDataType.DWord or PlcDataType.LInt or PlcDataType.ULInt;
    public bool SignedSelected => DataType is PlcDataType.DInt or PlcDataType.LInt;
    public bool UnsignedSelected => DataType is PlcDataType.UDInt or PlcDataType.ULInt or PlcDataType.DWord;
    public string SignedLabel => DataType is PlcDataType.LInt or PlcDataType.ULInt ? "LINT" : "DINT";
    public string UnsignedLabel => DataType is PlcDataType.LInt or PlcDataType.ULInt ? "ULINT" : "UDINT";
    public string AccessText => IsWritable ? "读写" : "只读";
    public string EditValue
    {
        get => _editValue;
        set
        {
            if (Set(ref _editValue, value ?? string.Empty))
            {
                Validation = string.Empty;
                Raise(nameof(HasPendingEdit));
                Raise(nameof(HasValidEdit));
            }
        }
    }
    public bool HasPendingEdit => !string.IsNullOrWhiteSpace(_editValue);
    public bool HasValidEdit => IsWritable && HasPendingEdit && PlcDataCodec.TryEncode(_editValue, DataType, out _, out _);
    public string PlcValue { get => _plcValue; private set => Set(ref _plcValue, value); }
    public string Comparison { get => _comparison; private set => Set(ref _comparison, value); }
    public bool HasComparison => !string.IsNullOrWhiteSpace(_comparison);
    public string Validation { get => _validation; private set => Set(ref _validation, value); }
    public bool Selected { get => _selected; set => Set(ref _selected, value); }
    public DateTimeOffset? LastRead => _lastRead;

    public void Apply(RegisterValue value)
    {
        _rawBytes = (byte[])value.RawBytes.Clone();
        _lastRead = value.ReadAt;
        PlcValue = value.DisplayValue;
        Comparison = value.SignedUnsignedComparison ?? string.Empty;
        Raise(nameof(HasComparison));
        Raise(nameof(LastRead));
    }

    public void ClearEdit() => EditValue = string.Empty;

    public void ClearRead()
    {
        _rawBytes = [];
        _lastRead = null;
        PlcValue = "—";
        Comparison = string.Empty;
        Raise(nameof(LastRead));
        Raise(nameof(HasComparison));
    }

    public void SetWritePermission(bool enabled)
    {
        if (!IsOutput)
            return;
        _definition = _definition with { WriteEnabled = enabled };
        DefinitionChanged?.Invoke(this, EventArgs.Empty);
        Raise(nameof(Definition));
        Raise(nameof(IsWritable));
        Raise(nameof(IsReadOnly));
        Raise(nameof(AccessText));
        Raise(nameof(WriteEnabled));
        Raise(nameof(HasValidEdit));
    }

    public void SetValidation(string message) => Validation = message;

    public void SetSignedMode(bool signed)
    {
        DataType = (DataType is PlcDataType.LInt or PlcDataType.ULInt)
            ? signed ? PlcDataType.LInt : PlcDataType.ULInt
            : signed ? PlcDataType.DInt : PlcDataType.UDInt;
    }

    public void SetDefinition(RegisterDefinition definition)
    {
        if (!string.Equals(_definition.Address, definition.Address, StringComparison.OrdinalIgnoreCase))
        {
            ClearRead();
            ClearEdit();
        }
        _definition = definition;
        TypeOptions = BuildTypeOptions(definition);
        Raise(string.Empty);
        Raise(nameof(TypeOptions));
        Raise(nameof(SelectedTypeOption));
        Raise(nameof(IsOutput));
        Raise(nameof(CanConfigureWrite));
        Raise(nameof(IsWritable));
        Raise(nameof(IsReadOnly));
        Raise(nameof(AccessText));
        Raise(nameof(WriteEnabled));
        Raise(nameof(HasSignedUnsignedToggle));
    }

    private bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
            return false;
        field = value;
        Raise(name);
        return true;
    }

    private void Raise([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    private static string DecodeRaw(byte[] raw, RegisterDefinition definition)
    {
        var address = PlcAddress.Parse(definition.Address);
        return address.BitOffset is { } bit
            ? (raw[0] & (1 << bit)) == 0 ? "FALSE" : "TRUE"
            : PlcDataCodec.Decode(raw, definition.DataType);
    }

    private static IReadOnlyList<RegisterTypeOption> BuildTypeOptions(RegisterDefinition definition)
    {
        var address = PlcAddress.Parse(definition.Address);
        var types = address.IsBit ? new[] { PlcDataType.Bool } : address.Prefix switch
        {
            "VB" or "MB" => new[] { PlcDataType.Byte, PlcDataType.SByte },
            "VW" => new[] { PlcDataType.Word, PlcDataType.Int, PlcDataType.UInt },
            "AIW" => new[] { PlcDataType.Word, PlcDataType.Int, PlcDataType.UInt },
            "VD" or "MD" => new[] { PlcDataType.DWord, PlcDataType.DInt, PlcDataType.UDInt, PlcDataType.Real, PlcDataType.LInt, PlcDataType.ULInt },
            _ => new[] { definition.DataType }
        };
        return types.Select(type => new RegisterTypeOption(type, type.ToString().ToUpperInvariant())).ToArray();
    }
}
