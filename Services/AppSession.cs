using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using PlcRegisterTool.Core.Models;
using PlcRegisterTool.Core.Services;
using PlcRegisterTool.ViewModels;

namespace PlcRegisterTool.Services;

public sealed record BatchWriteEntry(RegisterRowViewModel Row, RegisterDefinition Definition,
    string Value, PlcAccess Access, byte[] ExpectedBytes);

public sealed record BatchWritePlan(PlcConnectionSettings Connection, bool IoPoints,
    IReadOnlyList<BatchWriteEntry> Entries, int SelectedCount, int EmptyCount);

public sealed record BatchWriteResult(int Succeeded, int Failed, int NotExecuted,
    string? FailedAddress, string? Error);

public sealed class AppSession : INotifyPropertyChanged, IDisposable
{
    public const int MaxBatchWriteCount = 32;
    private static readonly JsonSerializerOptions ImportOptions = new()
    {
        Converters = { new JsonStringEnumConverter() }
    };
    private readonly IConfigurationStore _store;
    private readonly PlcController _controller;
    private readonly SemaphoreSlim _configGate = new(1, 1);
    private AppConfiguration _configuration = AppConfiguration.Empty;
    private bool _initialized;
    private bool _connected;
    private bool _busy;
    private bool _batchWriting;
    private string _status = "未连接";
    private DateTimeOffset? _lastSuccessfulRead;

    public event PropertyChangedEventHandler? PropertyChanged;
    public ObservableCollection<RegisterRowViewModel> Registers { get; } = [];
    public ObservableCollection<RegisterRowViewModel> IoPoints { get; } = [];
    public PlcConnectionSettings Connection => _configuration.Connection;
    public bool Connected { get => _connected; private set => Set(ref _connected, value); }
    public bool Busy { get => _busy; private set => Set(ref _busy, value); }
    public string Status { get => _status; private set => Set(ref _status, value); }
    public DateTimeOffset? LastSuccessfulRead { get => _lastSuccessfulRead; private set => Set(ref _lastSuccessfulRead, value); }
    public bool HasFreshData => Connected && LastSuccessfulRead is { } time && DateTimeOffset.UtcNow - time <= FreshnessWindow;
    public string FreshnessText => LastSuccessfulRead is { } time ? $"最近读取 {time.ToLocalTime():HH:mm:ss}" : "尚无读取数据";
    private TimeSpan FreshnessWindow => TimeSpan.FromMilliseconds(Math.Max(2000, Connection.PollIntervalMilliseconds * 3));

    public AppSession(IConfigurationStore store, PlcController controller)
    {
        _store = store;
        _controller = controller;
    }

    public async Task InitializeAsync()
    {
        if (_initialized)
            return;
        await _configGate.WaitAsync();
        try
        {
            if (_initialized)
                return;
            _configuration = await _store.LoadAsync();
            ValidateConfiguration(_configuration);
            RebuildRows(Registers, _configuration.Registers);
            RebuildRows(IoPoints, _configuration.IoPoints);
            _initialized = true;
            Raise(nameof(Connection));
        }
        finally { _configGate.Release(); }
    }

    public async Task SaveConnectionAsync(PlcConnectionSettings settings)
    {
        if (!IPAddress.TryParse(settings.IpAddress, out var ip) || ip.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork)
            throw new ArgumentException("请输入有效的 IPv4 地址。", nameof(settings));
        if (settings.Port is < 1 or > 65535 || settings.Rack is < 0 or > 15 || settings.Slot is < 0 or > 15 ||
            settings.PollIntervalMilliseconds is < 200 or > 10000)
            throw new ArgumentException("端口、机架、插槽或轮询间隔超出范围。", nameof(settings));

        Disconnect();
        _configuration = _configuration with { Connection = settings };
        await PersistAsync();
        Raise(nameof(Connection));
    }

    public async Task TestConnectionAsync(CancellationToken cancellationToken = default)
    {
        if (_batchWriting) throw new InvalidOperationException("批量写入正在执行，请等待完成。");
        Busy = true;
        Status = "连接中";
        try
        {
            await _controller.TestConnectionAsync(Connection, cancellationToken);
            Connected = true;
            Status = "已连接";
        }
        catch (Exception ex)
        {
            Connected = false;
            Status = $"连接失败：{ex.Message}";
            throw;
        }
        finally
        {
            Busy = false;
            Raise(nameof(HasFreshData));
        }
    }

    public Task<IReadOnlyList<RegisterValue>> ReadAsync(bool ioPoints, CancellationToken cancellationToken = default)
        => ReadRowsAsync(ioPoints ? IoPoints.ToArray() : Registers.ToArray(), cancellationToken);

    public Task<IReadOnlyList<RegisterValue>> ReadSelectedAsync(bool ioPoints, IReadOnlyCollection<Guid> selectedIds,
        CancellationToken cancellationToken = default)
    {
        if (selectedIds.Count == 0)
            throw new InvalidOperationException("请先勾选要循环读取的点位。");
        var ids = selectedIds.ToHashSet();
        var rows = (ioPoints ? IoPoints : Registers).Where(row => ids.Contains(row.Id)).ToArray();
        if (rows.Length != ids.Count)
            throw new InvalidOperationException("勾选的点位已变化，请重新选择。");
        if (rows.Any(row => PlcAddress.Parse(row.Address).Area == PlcArea.AnalogInput))
            throw new NotSupportedException("已选 AIW 当前不能安全读取；请取消勾选 AIW 后再开始循环。");
        return ReadRowsAsync(rows, cancellationToken);
    }

    private async Task<IReadOnlyList<RegisterValue>> ReadRowsAsync(
        IReadOnlyList<RegisterRowViewModel> rows, CancellationToken cancellationToken)
    {
        if (_batchWriting) throw new InvalidOperationException("批量写入正在执行，请等待完成。");
        foreach (var unsupported in rows.Where(x => PlcAddress.Parse(x.Address).Area == PlcArea.AnalogInput))
            unsupported.SetValidation("AIW 读取尚未验证；当前通信库不能安全访问模拟量输入区。");
        var supported = rows.Where(x => PlcAddress.Parse(x.Address).Area != PlcArea.AnalogInput).ToArray();
        var definitions = supported.ToDictionary(x => x.Id, x => x.Definition);
        var settings = Connection;
        Busy = true;
        try
        {
            var values = await _controller.ReadManyAsync(settings, definitions.Values.ToArray(), cancellationToken);
            foreach (var value in values)
            {
                var row = rows.FirstOrDefault(x => x.Id == value.RegisterId);
                if (Connection == settings && row?.Definition == definitions[value.RegisterId]) row.Apply(value);
            }
            if (Connection == settings)
            {
                Connected = true;
                Status = "已连接";
                if (values.Count > 0) LastSuccessfulRead = DateTimeOffset.UtcNow;
            }
            Raise(nameof(HasFreshData));
            Raise(nameof(FreshnessText));
            return values;
        }
        catch (Exception ex)
        {
            Connected = false;
            Status = $"通信失败：{ex.Message}";
            LastSuccessfulRead = null;
            Raise(nameof(HasFreshData));
            Raise(nameof(FreshnessText));
            throw;
        }
        finally { Busy = false; }
    }

    public async Task<RegisterValue> ReadOneAsync(RegisterRowViewModel row, bool ioPoints, CancellationToken cancellationToken = default)
    {
        if (_batchWriting) throw new InvalidOperationException("批量写入正在执行，请等待完成。");
        if (PlcAddress.Parse(row.Address).Area == PlcArea.AnalogInput)
        {
            row.SetValidation("AIW 读取尚未验证；当前通信库不能安全访问模拟量输入区。");
            throw new NotSupportedException("AIW 与数字输入 I 区不能混读。当前版本尚未实现经过验证的 AIW 读取。");
        }
        var rows = ioPoints ? IoPoints : Registers;
        var definition = row.Definition;
        var settings = Connection;
        Busy = true;
        try
        {
            var value = (await _controller.ReadManyAsync(settings, [definition], cancellationToken)).Single();
            if (Connection != settings || row.Definition != definition)
                throw new InvalidOperationException("读取期间地址或连接配置发生变化，已忽略旧读数。");
            row.Apply(value);
            Connected = true;
            Status = "已连接";
            LastSuccessfulRead = value.ReadAt;
            Raise(nameof(HasFreshData));
            Raise(nameof(FreshnessText));
            return value;
        }
        catch (Exception ex)
        {
            Connected = false;
            LastSuccessfulRead = null;
            Status = $"读取失败：{ex.Message}";
            Raise(nameof(HasFreshData));
            Raise(nameof(FreshnessText));
            throw;
        }
        finally { Busy = false; }
    }

    public async Task<RegisterValue> WriteAsync(RegisterRowViewModel row, string value, CancellationToken cancellationToken = default)
    {
        if (_batchWriting) throw new InvalidOperationException("批量写入正在执行，请等待完成。");
        return await WriteCoreAsync(row, value, cancellationToken, null, true);
    }

    public BatchWritePlan PrepareBatchWrite(bool ioPoints)
    {
        if (ioPoints)
            throw new InvalidOperationException("数值批量写入仅在寄存器页面支持 V/M 数值地址；I/Q 点位不参与批量写入。");
        var selected = Registers.Where(row => row.Selected).ToArray();
        if (selected.Length == 0)
            throw new InvalidOperationException("请先勾选要批量写入的寄存器。");
        var pending = selected.Where(row => row.HasPendingEdit).ToArray();
        if (pending.Length == 0)
            throw new InvalidOperationException("已勾选的记录均没有待写值；没有向 PLC 写入任何内容。");
        if (pending.Length > MaxBatchWriteCount)
            throw new InvalidOperationException($"一次最多写入 {MaxBatchWriteCount} 条；请减少勾选数量。");
        if (!HasFreshData)
            throw new InvalidOperationException("PLC 尚未连接或读数已过期，请先读取当前列表。");

        var entries = new List<BatchWriteEntry>(pending.Length);
        foreach (var row in pending)
        {
            var address = PlcAddress.Parse(row.Address);
            if (address.Area is not (PlcArea.Variable or PlcArea.Memory) || address.IsBit || !row.IsWritable)
                throw new InvalidOperationException($"{row.Address} 不是可写数值型 V/M 地址；请取消勾选或清空其待写值。");
            if (row.LastRead is not { } readAt || DateTimeOffset.UtcNow - readAt > FreshnessWindow)
                throw new InvalidOperationException($"{row.Address} 的回读已过期，请先重新读取。");
            RegisterDefinition.Create(row.Name, row.Address, row.DataType, row.WriteEnabled, row.Definition.Group);
            if (!PlcDataCodec.TryEncode(row.EditValue, row.DataType, out var bytes, out var error))
                throw new InvalidOperationException($"{row.Address} 的待写值无效：{error}");
            var access = PlcAccessMapper.Map(address, row.DataType);
            var collision = entries.FirstOrDefault(other =>
                other.Access.TransportArea == access.TransportArea &&
                other.Access.DataBlockNumber == access.DataBlockNumber &&
                other.Access.ByteOffset < access.ByteOffset + access.Width &&
                access.ByteOffset < other.Access.ByteOffset + other.Access.Width);
            if (collision is not null)
                throw new InvalidOperationException($"{collision.Definition.Address} 与 {row.Address} 覆盖同一 PLC 字节；请只勾选其中一条。");
            entries.Add(new(row, row.Definition, row.EditValue, access, bytes));
        }

        var byId = entries.ToDictionary(entry => entry.Definition.Id);
        var ordered = PlcAddressRules.SortByAddress(entries.Select(entry => entry.Definition))
            .Select(definition => byId[definition.Id]).ToArray();
        return new(Connection, ioPoints, Array.AsReadOnly(ordered), selected.Length, selected.Length - pending.Length);
    }

    public async Task<BatchWriteResult> ExecuteBatchWriteAsync(BatchWritePlan plan, CancellationToken cancellationToken = default)
    {
        if (_batchWriting) throw new InvalidOperationException("已有批量写入正在执行。");
        if (plan.IoPoints || plan.Entries.Count is < 1 or > MaxBatchWriteCount)
            throw new InvalidOperationException("批量写入预览无效，请重新预览。");
        EnsureBatchCurrent(plan, 0);
        _batchWriting = true;
        Busy = true;
        var succeeded = 0;
        try
        {
            for (var index = 0; index < plan.Entries.Count; index++)
            {
                var entry = plan.Entries[index];
                try
                {
                    EnsureBatchCurrent(plan, index);
                    var result = await WriteCoreAsync(entry.Row, entry.Value, cancellationToken,
                        () => BatchCurrent(plan, index), false);
                    if (!entry.ExpectedBytes.SequenceEqual(result.RawBytes))
                    {
                        Status = $"批量写入在 {entry.Definition.Address} 回读不一致，已停止";
                        return new(succeeded, 1, plan.Entries.Count - succeeded - 1,
                            entry.Definition.Address, "写入已发送，但 PLC 回读与待写值不一致；请重新读取核对。");
                    }
                    succeeded++;
                    Status = $"批量写入 {succeeded}/{plan.Entries.Count} 已回读确认";
                }
                catch (Exception ex)
                {
                    Status = $"批量写入在 {entry.Definition.Address} 停止：{ex.Message}";
                    return new(succeeded, 1, plan.Entries.Count - succeeded - 1, entry.Definition.Address, ex.Message);
                }
            }
            Status = $"批量写入完成，{succeeded} 条已回读确认";
            return new(succeeded, 0, 0, null, null);
        }
        finally { _batchWriting = false; Busy = false; }
    }

    private bool BatchCurrent(BatchWritePlan plan, int index)
    {
        if (!Connected || !HasFreshData || Connection != plan.Connection)
            return false;
        for (var i = index; i < plan.Entries.Count; i++)
        {
            var entry = plan.Entries[i];
            if (!Registers.Contains(entry.Row) || !entry.Row.Selected ||
                entry.Row.Definition != entry.Definition || entry.Row.EditValue != entry.Value ||
                entry.Row.LastRead is not { } readAt || DateTimeOffset.UtcNow - readAt > FreshnessWindow)
                return false;
        }
        return true;
    }

    private void EnsureBatchCurrent(BatchWritePlan plan, int index)
    {
        if (!BatchCurrent(plan, index))
            throw new InvalidOperationException("预览后连接、选择、待写值或读数发生变化，后续写入已取消。");
    }

    private async Task<RegisterValue> WriteCoreAsync(RegisterRowViewModel row, string value,
        CancellationToken cancellationToken, Func<bool>? batchCurrent, bool manageBusy)
    {
        if (!HasFreshData || row.LastRead is not { } rowRead || DateTimeOffset.UtcNow - rowRead > FreshnessWindow)
            throw new InvalidOperationException("PLC 数据未连接或已过期，当前禁止写入。");
        if (!row.IsWritable)
            throw new InvalidOperationException("当前点位为只读，通信层拒绝写入。");
        if (manageBusy) Busy = true;
        var settings = Connection;
        var definition = row.Definition;
        try
        {
            var result = await _controller.WriteAsync(settings, definition, value, cancellationToken,
                () => Connected && HasFreshData && Connection == settings && row.Definition == definition &&
                      row.EditValue == value &&
                      row.LastRead is { } readAt && DateTimeOffset.UtcNow - readAt <= FreshnessWindow &&
                      (batchCurrent?.Invoke() ?? true));
            if (Connection != settings || row.Definition != definition)
            {
                Status = "写入后配置已变化，已忽略旧回读；请检查 PLC 当前状态。";
                return result;
            }
            row.Apply(result);
            if (PlcDataCodec.TryEncode(value, row.DataType, out var expected, out _))
            {
                var address = PlcAddress.Parse(row.Address);
                var confirmed = address.BitOffset is { } bit
                    ? ((result.RawBytes[0] >> bit) & 1) == expected[0]
                    : expected.SequenceEqual(result.RawBytes);
                if (!confirmed)
                {
                    row.SetValidation("PLC 回读与写入值不一致；待写值已保留，请检查程序和现场。");
                    Status = "写入后 PLC 回读不一致";
                }
                else if (row.EditValue == value) row.ClearEdit();
            }
            LastSuccessfulRead = result.ReadAt;
            if (string.IsNullOrEmpty(row.Validation)) Status = "写入并回读完成";
            Raise(nameof(HasFreshData));
            Raise(nameof(FreshnessText));
            return result;
        }
        catch (Exception ex)
        {
            Connected = false;
            LastSuccessfulRead = null;
            Status = $"写入失败：{ex.Message}";
            Raise(nameof(HasFreshData));
            Raise(nameof(FreshnessText));
            throw;
        }
        finally { if (manageBusy) Busy = false; }
    }

    public async Task AddRegistersAsync(bool ioPoints, IEnumerable<RegisterDefinition> definitions)
    {
        await InitializeAsync();
        var current = ioPoints ? _configuration.IoPoints.ToList() : _configuration.Registers.ToList();
        var incoming = definitions.ToArray();
        foreach (var item in incoming)
        {
            if (PlcAddressRules.HasExactDuplicate(current.Concat(incoming), item))
                throw new InvalidOperationException($"{item.Address} / {item.DataType} 已存在，未添加重复记录。");
        }

        current.AddRange(incoming);
        if (ioPoints)
        {
            _configuration = _configuration with { IoPoints = current };
            foreach (var item in incoming) AddRow(IoPoints, item);
        }
        else
        {
            _configuration = _configuration with { Registers = current };
            foreach (var item in incoming) AddRow(Registers, item);
        }
        await PersistAsync();
    }

    public async Task UpdateRegisterAsync(RegisterRowViewModel row, RegisterDefinition updated, bool ioPoints)
    {
        var verified = RegisterDefinition.Create(updated.Name, updated.Address, updated.DataType,
            updated.WriteEnabled, updated.Group);
        updated = verified with { Id = updated.Id, SortOrder = updated.SortOrder, CreatedAt = updated.CreatedAt };
        var current = (ioPoints ? _configuration.IoPoints : _configuration.Registers).ToList();
        if (PlcAddressRules.HasExactDuplicate(current, updated))
            throw new InvalidOperationException($"{updated.Address} / {updated.DataType} 已存在。");
        var index = current.FindIndex(x => x.Id == row.Id);
        if (index < 0)
            return;
        current[index] = updated;
        row.SetDefinition(updated);
        _configuration = ioPoints
            ? _configuration with { IoPoints = current }
            : _configuration with { Registers = current };
        await PersistAsync();
    }

    public async Task DeleteRegistersAsync(bool ioPoints, IEnumerable<Guid> ids)
    {
        var selected = ids.ToHashSet();
        var current = (ioPoints ? _configuration.IoPoints : _configuration.Registers).Where(x => !selected.Contains(x.Id)).ToArray();
        if (ioPoints)
        {
            _configuration = _configuration with { IoPoints = current };
            foreach (var row in IoPoints.Where(x => selected.Contains(x.Id)).ToArray()) IoPoints.Remove(row);
        }
        else
        {
            _configuration = _configuration with { Registers = current };
            foreach (var row in Registers.Where(x => selected.Contains(x.Id)).ToArray()) Registers.Remove(row);
        }
        await PersistAsync();
    }

    public async Task SetWritePermissionAsync(RegisterRowViewModel row, bool enabled, bool ioPoints)
    {
        var updated = row.Definition with { WriteEnabled = enabled };
        await UpdateRegisterAsync(row, updated, ioPoints);
    }

    public async Task ImportAsync(Stream input)
    {
        var imported = await JsonSerializer.DeserializeAsync<AppConfiguration>(input, ImportOptions)
            ?? throw new InvalidDataException("配置文件为空。");
        ValidateConfiguration(imported);
        imported = imported with
        {
            IoPoints = imported.IoPoints.Select(item => PlcAddress.Parse(item.Address).Area == PlcArea.Output
                ? item with { WriteEnabled = false } : item).ToArray()
        };
        await _store.SaveAsync(imported);
        Disconnect();
        _configuration = imported;
        RebuildRows(Registers, imported.Registers);
        RebuildRows(IoPoints, imported.IoPoints);
        Raise(nameof(Connection));
    }

    public Task ExportAsync(string path) => new JsonConfigurationStore(path).SaveAsync(_configuration);

    public void Disconnect()
    {
        _controller.Disconnect();
        foreach (var row in Registers.Concat(IoPoints)) row.ClearRead();
        Connected = false;
        LastSuccessfulRead = null;
        Status = "未连接";
        Raise(nameof(HasFreshData));
        Raise(nameof(FreshnessText));
    }

    public void Dispose()
    {
        _controller.Dispose();
        _configGate.Dispose();
    }

    private async Task PersistAsync()
    {
        await _store.SaveAsync(_configuration);
    }

    private void RebuildRows(ObservableCollection<RegisterRowViewModel> target, IEnumerable<RegisterDefinition> definitions)
    {
        target.Clear();
        foreach (var item in definitions.OrderBy(x => x.SortOrder).ThenBy(x => x.CreatedAt))
            AddRow(target, item);
    }

    private void AddRow(ObservableCollection<RegisterRowViewModel> target, RegisterDefinition item)
    {
        var row = new RegisterRowViewModel(item);
        row.DefinitionChanged += async (_, _) => await OnDefinitionChangedAsync(row, ReferenceEquals(target, IoPoints));
        target.Add(row);
    }

    private static void ValidateConfiguration(AppConfiguration configuration)
    {
        if (configuration.Version != 1 || configuration.Connection is null ||
            configuration.Registers is null || configuration.IoPoints is null)
            throw new InvalidDataException("配置版本或记录结构不受支持。");
        if (!IPAddress.TryParse(configuration.Connection.IpAddress, out var ip) ||
            ip.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork ||
            configuration.Connection.Port is < 1 or > 65535 ||
            configuration.Connection.Rack is < 0 or > 15 || configuration.Connection.Slot is < 0 or > 15 ||
            configuration.Connection.PollIntervalMilliseconds is < 200 or > 10000)
            throw new InvalidDataException("配置中的连接参数无效。");
        var ids = new HashSet<Guid>();
        foreach (var (list, ioPoints) in new[] { (configuration.Registers, false), (configuration.IoPoints, true) })
        {
            foreach (var item in list)
            {
                if (!ids.Add(item.Id)) throw new InvalidDataException("配置包含重复的记录 ID。");
                var verified = RegisterDefinition.Create(item.Name, item.Address, item.DataType, item.WriteEnabled, item.Group);
                if (verified.Address != item.Address || verified.WriteEnabled != item.WriteEnabled ||
                    ioPoints != (PlcAddress.Parse(item.Address).Area is PlcArea.Input or PlcArea.Output))
                    throw new InvalidDataException($"{item.Address} 的区域或写入权限无效。");
                if (PlcAddressRules.HasExactDuplicate(list, item))
                    throw new InvalidDataException($"{item.Address} 存在重复记录。");
            }
        }
    }

    private async Task OnDefinitionChangedAsync(RegisterRowViewModel row, bool ioPoints)
    {
        var current = (ioPoints ? _configuration.IoPoints : _configuration.Registers).ToList();
        var index = current.FindIndex(x => x.Id == row.Id);
        if (index < 0) return;
        current[index] = row.Definition;
        _configuration = ioPoints ? _configuration with { IoPoints = current } : _configuration with { Registers = current };
        try { await PersistAsync(); }
        catch (Exception ex) { Status = $"本地保存失败：{ex.Message}"; }
    }

    private bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        return true;
    }

    private void Raise([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
