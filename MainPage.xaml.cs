using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Net;
using Microsoft.Maui.ApplicationModel.DataTransfer;
using PlcRegisterTool.Core.Models;
using PlcRegisterTool.Core.Services;
using PlcRegisterTool.Services;
using PlcRegisterTool.ViewModels;

namespace PlcRegisterTool;

public partial class MainPage : ContentPage
{
    private readonly AppSession _session;
    private readonly bool _ioPage;
    private readonly ILocalWifiInfoProvider _wifi;
    private readonly PlcDiscoveryService _discovery;
    private readonly ObservableCollection<RegisterRowViewModel> _visibleRows = [];
    private CancellationTokenSource? _pollCancellation;
    private bool _initialized;
    private bool _selectingAll;
    private bool _resettingFilters;
    private bool _monitoringRequested;
    private bool _selectedOnlyRequested;
    private string _areaFilter = "全部";

    public MainPage(AppSession session, bool ioPage, ILocalWifiInfoProvider wifi, PlcDiscoveryService discovery)
    {
        InitializeComponent();
        _session = session;
        _ioPage = ioPage;
        _wifi = wifi;
        _discovery = discovery;
        RegisterList.ItemsSource = _visibleRows;
        PageTitle.Text = ioPage ? "I/O 点位" : "寄存器";
        PageSubtitle.Text = ioPage ? "输入 I 只读，输出 Q 默认只读" : "V / M / AIW 地址监视与读写";
        AreaPicker.Items.Add("全部");
        foreach (var item in ioPage
                     ? new[] { "输入 I", "输出 Q" }
                     : new[] { "V 位", "V 字节", "V 字", "V 双字", "M 位", "M 字节", "M 双字", "AIW" })
            AreaPicker.Items.Add(item);
        AreaPicker.SelectedIndex = 0;
        SortPicker.Items.Add("地址升序");
        SortPicker.Items.Add("名称升序");
        SortPicker.Items.Add("创建顺序");
        SortPicker.SelectedIndex = 0;
        TypeFilterPicker.Items.Add("全部类型");
        foreach (var type in Enum.GetValues<PlcDataType>()) TypeFilterPicker.Items.Add(type.ToString().ToUpperInvariant());
        TypeFilterPicker.SelectedIndex = 0;
        AccessFilterPicker.Items.Add("全部权限");
        AccessFilterPicker.Items.Add("只读");
        AccessFilterPicker.Items.Add("读写");
        AccessFilterPicker.SelectedIndex = 0;
        _session.PropertyChanged += OnSessionChanged;
        _wifi.Changed += OnWifiChanged;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        if (!_initialized)
        {
            try { await _session.InitializeAsync(); }
            catch (Exception ex)
            {
                await DisplayAlertAsync("本地配置无法读取", $"{ex.Message}。原配置文件保持不变。", "确定");
                return;
            }
            IpEntry.Text = _session.Connection.IpAddress;
            PortEntry.Text = _session.Connection.Port.ToString(CultureInfo.InvariantCulture);
            RackEntry.Text = _session.Connection.Rack.ToString(CultureInfo.InvariantCulture);
            SlotEntry.Text = _session.Connection.Slot.ToString(CultureInfo.InvariantCulture);
            PollEntry.Text = _session.Connection.PollIntervalMilliseconds.ToString(CultureInfo.InvariantCulture);
            _initialized = true;
            RefreshRows();
            RefreshStatus();
        }
        if (_monitoringRequested && _pollCancellation is null)
            StartPolling();
        RefreshLocalIp();
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        StopPolling();
    }

    private ObservableCollection<RegisterRowViewModel> CurrentRows => _ioPage ? _session.IoPoints : _session.Registers;

    private void OnSettingsClicked(object? sender, EventArgs args)
    {
        SettingsPanel.IsVisible = !SettingsPanel.IsVisible;
        if (SettingsPanel.IsVisible)
        {
            FilterPanel.IsVisible = false;
            RefreshFilterButton();
            RefreshLocalIp();
        }
    }

    private void OnFiltersClicked(object? sender, EventArgs args)
    {
        FilterPanel.IsVisible = !FilterPanel.IsVisible;
        if (FilterPanel.IsVisible) SettingsPanel.IsVisible = false;
        RefreshFilterButton();
    }

    private void OnClearFiltersClicked(object? sender, EventArgs args)
    {
        _resettingFilters = true;
        try
        {
            SearchEntry.Text = string.Empty;
            AreaPicker.SelectedIndex = 0;
            SortPicker.SelectedIndex = 0;
            TypeFilterPicker.SelectedIndex = 0;
            AccessFilterPicker.SelectedIndex = 0;
        }
        finally { _resettingFilters = false; }
        _areaFilter = "全部";
        RefreshRows();
    }

    private void RefreshFilterButton()
    {
        var count = (string.IsNullOrWhiteSpace(SearchEntry.Text) ? 0 : 1) +
                    (AreaPicker.SelectedIndex > 0 ? 1 : 0) +
                    (SortPicker.SelectedIndex > 0 ? 1 : 0) +
                    (TypeFilterPicker.SelectedIndex > 0 ? 1 : 0) +
                    (AccessFilterPicker.SelectedIndex > 0 ? 1 : 0);
        FilterButton.Text = (FilterPanel.IsVisible ? "收起筛选" : "筛选") +
                            (count > 0 ? $" ({count})" : string.Empty);
    }

    private WifiSubnet? RefreshLocalIp()
    {
        try
        {
            var wifi = _wifi.GetCurrentWifi();
            LocalIpLabel.Text = wifi is null
                ? "本机 Wi-Fi IP：未连接 Wi-Fi 或 Wi-Fi 不是当前活动网络"
                : $"本机 Wi-Fi IP：{wifi.IpAddress}/{wifi.PrefixLength}";
            return wifi;
        }
        catch (Exception ex)
        {
            LocalIpLabel.Text = $"本机 Wi-Fi IP：获取失败（{ex.Message}）";
            return null;
        }
    }

    private async void OnScanClicked(object? sender, EventArgs args)
    {
        if (!await EnsureLocalNetworkPermissionAsync()) return;
        var wifi = RefreshLocalIp();
        if (wifi is null)
        {
            SettingsPanel.IsVisible = true;
            await DisplayAlertAsync("无法扫描", "请先连接 PLC 所在 Wi-Fi，并确认它是手机当前活动网络。", "确定");
            return;
        }

        ScanScope scope;
        try { scope = wifi.CreateScanScope(); }
        catch (Exception ex) { await DisplayAlertAsync("无法扫描", ex.Message, "确定"); return; }
        if (scope.Candidates.Count == 0)
        {
            await DisplayAlertAsync("没有可扫描地址", $"当前网段 {scope.Cidr} 没有其他主机地址。", "确定");
            return;
        }

        var settings = _session.Connection;
        var limited = scope.LimitedTo24 ? "较大网段仅扫描手机所在的 /24。" : string.Empty;
        if (!await DisplayAlertAsync("扫描当前 Wi-Fi",
                $"本机 {wifi.IpAddress}/{wifi.PrefixLength}；目标范围 {scope.Cidr}，共 {scope.Candidates.Count} 个地址，端口 {settings.Port}。{limited}仅尝试 TCP/S7 握手，不读取或写入 PLC 数据。开始扫描？",
                "开始", "取消")) return;

        using var cancellation = new CancellationTokenSource();
        void CancelIfWifiChanged()
        {
            if (_wifi.GetCurrentWifi() != wifi) cancellation.Cancel();
        }
        _wifi.Changed += CancelIfWifiChanged;
        var status = new Label { Text = $"正在扫描 {scope.Cidr}", FontSize = 14, TextColor = Color.FromArgb("#44534F") };
        var progressLabel = new Label { Text = $"0 / {scope.Candidates.Count}", FontSize = 12, TextColor = Color.FromArgb("#647570") };
        var progressBar = new ProgressBar { Progress = 0, ProgressColor = Color.FromArgb("#176B62") };
        var resultRows = new VerticalStackLayout { Spacing = 8 };
        var resultsScroll = new ScrollView { Content = resultRows };
        var close = new Button { Text = "取消扫描" };
        var layout = new Grid { Padding = new Thickness(16, 18), RowSpacing = 10 };
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Star });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var header = new VerticalStackLayout
        {
            Spacing = 5,
            Children =
            {
                new Label { Text = "发现局域网设备", FontSize = 20, FontAttributes = FontAttributes.Bold },
                status
            }
        };
        layout.Add(header); Grid.SetRow(header, 0);
        var progressPanel = new VerticalStackLayout { Spacing = 4, Children = { progressLabel, progressBar } };
        layout.Add(progressPanel); Grid.SetRow(progressPanel, 1);
        layout.Add(resultsScroll); Grid.SetRow(resultsScroll, 2);
        layout.Add(close); Grid.SetRow(close, 3);
        var modal = new ContentPage { Title = "扫描 PLC", Content = layout, BackgroundColor = Color.FromArgb("#E9EFED") };
        var completed = false;
        modal.Disappearing += (_, _) => { if (!completed) cancellation.Cancel(); };
        close.Clicked += async (_, _) =>
        {
            if (!completed)
            {
                cancellation.Cancel();
                close.Text = "关闭";
            }
            else await modal.Navigation.PopModalAsync();
        };

        await Navigation.PushModalAsync(new NavigationPage(modal));
        var progress = new Progress<DiscoveryProgress>(value => MainThread.BeginInvokeOnMainThread(() =>
        {
            progressLabel.Text = $"{value.Probed} / {value.Total} · TCP 开放 {value.TcpOpen} · S7 握手 {value.Handshakes}";
            progressBar.Progress = value.Total == 0 ? 0 : (double)value.Probed / value.Total;
        }));
        try
        {
            var results = await _discovery.ScanAsync(wifi, settings, progress, cancellation.Token);
            status.Text = results.Count == 0 ? "没有发现端口开放的设备。" :
                $"发现 {results.Count} 个端口开放地址，其中 {results.Count(x => x.Verified)} 个完成 S7 握手。";
            foreach (var candidate in results)
            {
                var ip = new Label { Text = candidate.IpAddress, FontSize = 16, FontAttributes = FontAttributes.Bold,
                    VerticalTextAlignment = TextAlignment.Center };
                var detail = new Label { Text = candidate.Status, FontSize = 11, TextColor = Color.FromArgb("#647570") };
                var description = new VerticalStackLayout { Spacing = 2, Children = { ip, detail } };
                var choose = new Button { Text = "使用并连接", IsEnabled = candidate.Verified,
                    MinimumWidthRequest = 110, Padding = new Thickness(8, 6) };
                var row = new Grid { ColumnDefinitions = { new ColumnDefinition { Width = GridLength.Star },
                    new ColumnDefinition { Width = GridLength.Auto } }, Padding = new Thickness(10, 8),
                    BackgroundColor = Colors.White, ColumnSpacing = 8 };
                row.Add(description); Grid.SetColumn(description, 0);
                row.Add(choose); Grid.SetColumn(choose, 1);
                resultRows.Children.Add(row);
                choose.Clicked += async (_, _) =>
                {
                    choose.IsEnabled = false;
                    await UseDiscoveredIpAsync(candidate.IpAddress, settings, modal);
                };
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            status.Text = "扫描已取消。";
        }
        catch (Exception ex)
        {
            status.Text = $"扫描失败：{ex.Message}";
        }
        finally
        {
            _wifi.Changed -= CancelIfWifiChanged;
            completed = true;
            close.Text = "关闭";
        }
    }

    private async Task UseDiscoveredIpAsync(string ipAddress, PlcConnectionSettings scannedSettings, ContentPage modal)
    {
        try
        {
            _monitoringRequested = false;
            _selectedOnlyRequested = false;
            StopPolling();
            await _session.SaveConnectionAsync(scannedSettings with { IpAddress = ipAddress });
            IpEntry.Text = ipAddress;
            await modal.Navigation.PopModalAsync();
            try
            {
                await _session.TestConnectionAsync();
                _monitoringRequested = true;
                RefreshSelectionCount();
                StartPolling();
                await DisplayAlertAsync("已保存并连接", $"已使用 {ipAddress}:{scannedSettings.Port}。S7 握手成功，但 CPU 型号尚未验证。", "确定");
            }
            catch (Exception ex)
            {
                SettingsPanel.IsVisible = true;
                await DisplayAlertAsync("IP 已保存，连接失败", $"{ipAddress} 已保存。请检查机架/插槽或网络状态：{ex.Message}", "确定");
            }
        }
        catch (Exception ex) { await modal.DisplayAlertAsync("无法保存扫描结果", ex.Message, "确定"); }
    }

    private async void OnTestConnectionClicked(object? sender, EventArgs args)
    {
        try
        {
            if (!await EnsureLocalNetworkPermissionAsync()) return;
            await _session.TestConnectionAsync();
            _monitoringRequested = true;
            _selectedOnlyRequested = false;
            RefreshSelectionCount();
            await DisplayAlertAsync("连接成功", $"PLC TCP {_session.Connection.Port} 会话已建立；本操作未写入任何 PLC 地址。", "确定");
            StartPolling();
        }
        catch (Exception ex) { await DisplayAlertAsync("连接失败", ex.Message, "确定"); }
    }

    private async void OnReadAllClicked(object? sender, EventArgs args)
    {
        try
        {
            if (!await EnsureLocalNetworkPermissionAsync()) return;
            await _session.ReadAsync(_ioPage);
            _monitoringRequested = true;
            _selectedOnlyRequested = false;
            RefreshRows(); StartPolling();
        }
        catch (Exception ex) { await DisplayAlertAsync("读取失败", ex.Message, "确定"); }
    }

    private async void OnSelectedReadClicked(object? sender, EventArgs args)
    {
        if (_selectedOnlyRequested)
        {
            _selectedOnlyRequested = false;
            _monitoringRequested = false;
            StopPolling();
            RefreshSelectionCount();
            return;
        }

        var selected = CurrentRows.Where(row => row.Selected).Select(row => row.Id).ToArray();
        if (selected.Length == 0)
        {
            await DisplayAlertAsync("没有选中点位", "先勾选需要循环读取的记录。", "确定");
            return;
        }
        try
        {
            if (!await EnsureLocalNetworkPermissionAsync()) return;
            await _session.ReadSelectedAsync(_ioPage, selected);
            _selectedOnlyRequested = true;
            _monitoringRequested = true;
            RefreshSelectionCount();
            StartPolling();
        }
        catch (Exception ex) { await DisplayAlertAsync("已选读取失败", ex.Message, "确定"); }
    }

    private async void OnSaveConnectionClicked(object? sender, EventArgs args)
    {
        if (!IPAddress.TryParse(IpEntry.Text?.Trim(), out var ip) || ip.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork ||
            !int.TryParse(PortEntry.Text, out var port) || !short.TryParse(RackEntry.Text, out var rack) ||
            !short.TryParse(SlotEntry.Text, out var slot) || !int.TryParse(PollEntry.Text, out var interval))
        {
            await DisplayAlertAsync("设置无效", "请输入有效的 IPv4 地址、端口、机架、插槽和轮询间隔。", "确定");
            return;
        }
        try
        {
            await _session.SaveConnectionAsync(new(ip.ToString(), port, rack, slot, interval));
            _monitoringRequested = false;
            _selectedOnlyRequested = false;
            StopPolling();
            RefreshSelectionCount();
            SettingsPanel.IsVisible = false;
            RefreshStatus();
            await DisplayAlertAsync("已保存", "连接设置已保存到本机。", "确定");
        }
        catch (Exception ex) { await DisplayAlertAsync("设置无效", ex.Message, "确定"); }
    }

    private async void OnAddClicked(object? sender, EventArgs args)
    {
        var name = await DisplayPromptAsync("新增点位", "自定义名称", "下一步", "取消", "例如：电机运行状态");
        if (name is null) return;
        var address = await DisplayPromptAsync("新增点位", "地址", "下一步", "取消",
            _ioPage ? "例如：I0.0 或 Q0.0" : "例如：V0.0、VB0、VW0、VD0、M0.0、AIW0");
        if (address is null) return;
        if (!PlcAddress.TryParse(address, out var parsed, out var error))
        {
            await DisplayAlertAsync("地址无效", error, "确定"); return;
        }
        if (_ioPage != (parsed!.Area is PlcArea.Input or PlcArea.Output) || (_ioPage && !parsed.IsBit))
        {
            await DisplayAlertAsync("区域不匹配", _ioPage ? "I/O 页面当前只接受 I/Q 位地址。" : "寄存器页面只接受 V、M 和 AIW 地址。", "确定"); return;
        }
        var type = parsed.IsBit ? PlcDataType.Bool : await SelectDataTypeAsync(parsed.Prefix);
        if (type is null) return;
        var group = await DisplayPromptAsync("分组", "可选分组名称", "完成", "跳过", "例如：传感器") ?? string.Empty;
        try
        {
            var definition = RegisterDefinition.Create(name, address, type.Value, group: group);
            if (!await ConfirmSameAddressDifferentTypesAsync([definition])) return;
            await _session.AddRegistersAsync(_ioPage, [definition]);
            RefreshRows();
        }
        catch (Exception ex) { await DisplayAlertAsync("未添加", ex.Message, "确定"); }
    }

    private async void OnBulkClicked(object? sender, EventArgs args)
    {
        var kinds = _ioPage ? new[] { "I", "Q" } : new[] { "V 位", "VB", "VW", "VD", "M 位", "MB", "MD", "AIW" };
        var prefix = await DisplayActionSheetAsync("选择地址类型", "取消", null, kinds);
        if (string.IsNullOrEmpty(prefix) || prefix == "取消") return;
        var startHint = _ioPage ? $"例如：{prefix}0.0" : prefix switch { "V 位" => "V0.0", "M 位" => "M0.0", _ => $"{prefix}0" };
        var start = await DisplayPromptAsync("批量新增", "起始地址", "下一步", "取消", startHint);
        if (start is null) return;
        if (!PlcAddress.TryParse(start, out var parsed, out var parseError))
        {
            await DisplayAlertAsync("地址无效", parseError, "确定"); return;
        }
        if (_ioPage != (parsed!.Area is PlcArea.Input or PlcArea.Output) || (_ioPage && !parsed.IsBit))
        {
            await DisplayAlertAsync("地址类型不匹配", "请在当前页面使用对应的地址格式。", "确定"); return;
        }
        var expectedPrefix = prefix switch { "V 位" => "V", "M 位" => "M", _ => prefix };
        if (parsed.Prefix != expectedPrefix)
        {
            await DisplayAlertAsync("起始地址不匹配", $"选择了 {expectedPrefix}，请输入以 {expectedPrefix} 开头的地址。", "确定"); return;
        }
        var countText = await DisplayPromptAsync("批量新增", "新增数量（1 到 2000）", "下一步", "取消", "10", keyboard: Keyboard.Numeric);
        if (countText is null) return;
        if (!int.TryParse(countText, out var count) || count is < 1 or > 2000)
        {
            await DisplayAlertAsync("数量无效", "请输入 1 到 2000 之间的数量。", "确定"); return;
        }
        var type = parsed.IsBit ? PlcDataType.Bool : await SelectDataTypeAsync(parsed.Prefix);
        if (type is null) return;
        var namePrefix = await DisplayPromptAsync("批量新增", "名称前缀", "预览", "取消", "点位");
        if (namePrefix is null) return;
        var group = await DisplayPromptAsync("批量新增", "可选分组名称", "预览", "跳过", "例如：生产线 A") ?? string.Empty;
        try
        {
            var addresses = PlcAddressRules.Generate(start, type.Value, count);
            var preview = string.Join(Environment.NewLine, addresses.Take(20).Select((x, i) => $"{namePrefix}{i + 1:00}   {x}"));
            if (addresses.Count > 20) preview += $"{Environment.NewLine}……另有 {addresses.Count - 20} 条";
            if (!await DisplayAlertAsync("确认批量新增", preview, "创建", "返回")) return;
            var definitions = addresses.Select((address, i) => RegisterDefinition.Create($"{namePrefix}{i + 1:00}", address, type.Value, group: group)).ToArray();
            if (!await ConfirmSameAddressDifferentTypesAsync(definitions)) return;
            await _session.AddRegistersAsync(_ioPage, definitions);
            RefreshRows();
        }
        catch (Exception ex) { await DisplayAlertAsync("批量新增失败", ex.Message, "确定"); }
    }

    private async void OnPasteClicked(object? sender, EventArgs args)
    {
        var editor = new Editor
        {
            Placeholder = "每行一个地址，或 地址|名称|类型；例如 VD0|目标速度|DINT",
            AutoSize = EditorAutoSizeOption.TextChanges,
            HeightRequest = 230,
            MaxLength = 30000,
            BackgroundColor = Colors.White
        };
        var modal = new ContentPage
        {
            Title = "粘贴地址",
            BackgroundColor = Color.FromArgb("#E9EFED")
        };
        var preview = new Button { Text = "预览并导入" };
        var cancel = new Button { Text = "取消", BackgroundColor = Color.FromArgb("#647570") };
        modal.Content = new VerticalStackLayout
        {
            Padding = new Thickness(16, 20),
            Spacing = 12,
            Children =
            {
                new Label { Text = "批量粘贴", FontSize = 20, FontAttributes = FontAttributes.Bold },
                editor,
                preview,
                cancel
            }
        };
        cancel.Clicked += async (_, _) => await Navigation.PopModalAsync();
        preview.Clicked += async (_, _) =>
        {
            var closed = false;
            try
            {
                var records = ParsePastedDefinitions(editor.Text);
                var lines = records.Take(20).Select(x => $"{x.Address}   {x.Name}   {x.DataType}");
                var description = string.Join(Environment.NewLine, lines);
                if (records.Length > 20) description += $"{Environment.NewLine}……另有 {records.Length - 20} 条";
                await Navigation.PopModalAsync();
                closed = true;
                if (!await DisplayAlertAsync($"确认导入 {records.Length} 条", description, "导入", "取消")) return;
                if (!await ConfirmSameAddressDifferentTypesAsync(records)) return;
                await _session.AddRegistersAsync(_ioPage, records);
                RefreshRows();
            }
            catch (Exception ex)
            {
                if (closed) await DisplayAlertAsync("地址导入失败", ex.Message, "确定");
                else await modal.DisplayAlertAsync("地址导入失败", ex.Message, "确定");
            }
        };
        await Navigation.PushModalAsync(new NavigationPage(modal));
    }

    private RegisterDefinition[] ParsePastedDefinitions(string? text)
    {
        var entries = (text ?? string.Empty).Split(['\r', '\n', ';', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (entries.Length is < 1 or > 2000)
            throw new ArgumentException("每次导入须为 1 到 2000 个地址。");
        var results = new List<RegisterDefinition>(entries.Length);
        for (var i = 0; i < entries.Length; i++)
        {
            var cells = entries[i].Split('|', StringSplitOptions.TrimEntries);
            if (cells.Length is < 1 or > 3)
                throw new FormatException($"第 {i + 1} 行格式无效。");
            var address = PlcAddress.Parse(cells[0]);
            if (_ioPage != (address.Area is PlcArea.Input or PlcArea.Output))
                throw new FormatException($"第 {i + 1} 行地址不属于当前页面。");
            var type = cells.Length >= 3
                ? Enum.TryParse<PlcDataType>(cells[2], true, out var parsed) ? parsed : throw new FormatException($"第 {i + 1} 行数据类型无效。")
                : DefaultType(address);
            var name = cells.Length >= 2 && !string.IsNullOrWhiteSpace(cells[1]) ? cells[1] : $"点位 {address.FormatAt(address.ByteOffset)}";
            results.Add(RegisterDefinition.Create(name, cells[0], type));
        }
        return results.ToArray();
    }

    private static PlcDataType DefaultType(PlcAddress address) => address.Prefix switch
    {
        "V" or "M" or "I" or "Q" => PlcDataType.Bool,
        "VB" or "MB" => PlcDataType.Byte,
        "VW" or "AIW" => PlcDataType.Int,
        "VD" or "MD" => PlcDataType.DInt,
        _ => throw new NotSupportedException($"{address.Prefix} 尚未支持。")
    };

    private async Task<bool> ConfirmSameAddressDifferentTypesAsync(IEnumerable<RegisterDefinition> incoming)
    {
        var count = incoming.Count(x => CurrentRows.Any(row => row.Address == x.Address && row.DataType != x.DataType));
        return count == 0 || await DisplayAlertAsync("相同地址的不同解释",
            $"有 {count} 条地址已存在，但数据类型不同。它们将并列显示，不会覆盖原配置。继续？", "继续", "取消");
    }

    private async void OnImportConfigClicked(object? sender, EventArgs args)
    {
        try
        {
            var file = await FilePicker.Default.PickAsync(new PickOptions { PickerTitle = "选择寄存器配置 JSON" });
            if (file is null) return;
            if (!await DisplayAlertAsync("替换本地配置", "导入将替换连接设置、寄存器和 I/O 清单；Q 写权限会恢复为只读，待写值不导入。确认继续？", "导入", "取消")) return;
            await using var stream = await file.OpenReadAsync();
            _monitoringRequested = false;
            _selectedOnlyRequested = false;
            StopPolling();
            RefreshSelectionCount();
            await _session.ImportAsync(stream);
            IpEntry.Text = _session.Connection.IpAddress;
            PortEntry.Text = _session.Connection.Port.ToString(CultureInfo.InvariantCulture);
            RackEntry.Text = _session.Connection.Rack.ToString(CultureInfo.InvariantCulture);
            SlotEntry.Text = _session.Connection.Slot.ToString(CultureInfo.InvariantCulture);
            PollEntry.Text = _session.Connection.PollIntervalMilliseconds.ToString(CultureInfo.InvariantCulture);
            RefreshRows(); RefreshStatus();
            await DisplayAlertAsync("导入完成", "配置已保存到本机，未连接或写入 PLC。", "确定");
        }
        catch (Exception ex) { await DisplayAlertAsync("导入失败", ex.Message, "确定"); }
    }

    private async void OnExportConfigClicked(object? sender, EventArgs args)
    {
        try
        {
            var path = Path.Combine(FileSystem.CacheDirectory, "plc-register-config.json");
            await _session.ExportAsync(path);
            await Share.Default.RequestAsync(new ShareFileRequest
            {
                Title = "导出寄存器配置",
                File = new ShareFile(path)
            });
        }
        catch (Exception ex) { await DisplayAlertAsync("导出失败", ex.Message, "确定"); }
    }

    private void OnDisconnectClicked(object? sender, EventArgs args)
    {
        _monitoringRequested = false;
        _selectedOnlyRequested = false;
        StopPolling();
        RefreshSelectionCount();
        _session.Disconnect();
        RefreshStatus();
    }

    private async Task<bool> EnsureLocalNetworkPermissionAsync()
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(37)) return true;
        var status = await Permissions.CheckStatusAsync<LocalNetworkPermission>();
        if (status != PermissionStatus.Granted)
            status = await Permissions.RequestAsync<LocalNetworkPermission>();
        if (status == PermissionStatus.Granted) return true;
        await DisplayAlertAsync("需要局域网权限", "允许访问本地网络后才能直连 PLC。", "确定");
        return false;
    }

    private async void OnSelectAllClicked(object? sender, EventArgs args)
    {
        _selectingAll = !_selectingAll;
        foreach (var row in _visibleRows) row.Selected = _selectingAll;
        SelectAllToolbarItem.Text = _selectingAll ? "取消筛选全选" : "筛选全选";
        RefreshSelectionCount();
        await Task.Yield();
    }

    private void OnSelectPageClicked(object? sender, EventArgs args)
    {
        foreach (var row in CurrentRows) row.Selected = true;
        _selectingAll = true;
        SelectAllToolbarItem.Text = "取消筛选全选";
        RefreshSelectionCount();
    }

    private void OnClearSelectionClicked(object? sender, EventArgs args)
    {
        foreach (var row in CurrentRows) row.Selected = false;
        _selectingAll = false;
        SelectAllToolbarItem.Text = "筛选全选";
        RefreshSelectionCount();
    }

    private void OnSelectionChanged(object? sender, CheckedChangedEventArgs args) => RefreshSelectionCount();

    private void RefreshSelectionCount()
    {
        var count = CurrentRows.Count(row => row.Selected);
        if (_selectedOnlyRequested && count == 0)
        {
            _selectedOnlyRequested = false;
            _monitoringRequested = false;
            StopPolling();
        }
        DeleteToolbarItem.Text = $"删除已选 ({count})";
        SelectedReadButton.Text = _selectedOnlyRequested ? $"停止循环 ({count})" : $"循环已选 ({count})";
    }

    private async void OnDeleteSelectedClicked(object? sender, EventArgs args)
    {
        var selected = CurrentRows.Where(x => x.Selected).Select(x => x.Id).ToArray();
        if (selected.Length == 0)
        {
            await DisplayAlertAsync("没有选择记录", "先勾选要删除的点位。", "确定"); return;
        }
        if (!await DisplayAlertAsync("确认删除", $"删除本页选中的 {selected.Length} 条配置（包括当前筛选之外的选中项）？不会写入 PLC。", "删除", "取消")) return;
        await _session.DeleteRegistersAsync(_ioPage, selected);
        _selectingAll = false;
        SelectAllToolbarItem.Text = "筛选全选";
        RefreshRows();
        RefreshSelectionCount();
    }

    private async void OnReadRowClicked(object? sender, EventArgs args)
    {
        if ((sender as BindableObject)?.BindingContext is not RegisterRowViewModel row) return;
        try { if (await EnsureLocalNetworkPermissionAsync()) await _session.ReadOneAsync(row, _ioPage); }
        catch (Exception ex) { await DisplayAlertAsync("读取失败", ex.Message, "确定"); }
    }

    private async void OnWriteRowClicked(object? sender, EventArgs args)
    {
        if ((sender as BindableObject)?.BindingContext is not RegisterRowViewModel row) return;
        if (!row.IsWritable || !_session.HasFreshData || row.LastRead is not { } lastRead ||
            DateTimeOffset.UtcNow - lastRead > TimeSpan.FromMilliseconds(Math.Max(2000, _session.Connection.PollIntervalMilliseconds * 3)))
        {
            await DisplayAlertAsync("禁止写入", "当前点位只读，或 PLC 数据尚未连接/已经过期。", "确定"); return;
        }
        var value = row.EditValue;
        var originalAddress = row.Address;
        var originalType = row.DataType;
        if (!await DisplayAlertAsync("确认写入", $"将 {value} 写入 {row.Name} ({row.Address})？", "写入", "取消")) return;
        try
        {
            var result = await _session.WriteAsync(row, value);
            PlcDataCodec.TryEncode(value, originalType, out var expected, out _);
            var parsed = PlcAddress.Parse(originalAddress);
            var confirmed = parsed.BitOffset is { } bit
                ? ((result.RawBytes[0] >> bit) & 1) == expected[0]
                : expected.SequenceEqual(result.RawBytes);
            await DisplayAlertAsync(confirmed ? "写入已回读" : "回读未确认",
                $"{originalAddress} 当前 PLC 值：{result.DisplayValue}" +
                (confirmed ? string.Empty : "。待写值已保留，请检查 PLC 程序。"), "确定");
        }
        catch (Exception ex) { await DisplayAlertAsync("写入失败", ex.Message, "确定"); }
    }

    private async void OnBatchWriteClicked(object? sender, EventArgs args)
    {
        BatchWritePlan plan;
        try { plan = _session.PrepareBatchWrite(_ioPage); }
        catch (Exception ex) { await DisplayAlertAsync("无法批量写入", ex.Message, "确定"); return; }

        if (!await ConfirmBatchWriteAsync(plan)) return;
        try
        {
            if (!await EnsureLocalNetworkPermissionAsync()) return;
            var result = await _session.ExecuteBatchWriteAsync(plan);
            var summary = $"已回读确认 {result.Succeeded} 条，失败 {result.Failed} 条，未执行 {result.NotExecuted} 条。";
            if (plan.EmptyCount > 0) summary += $"\n另有 {plan.EmptyCount} 条勾选项待写值为空，已跳过。";
            if (result.FailedAddress is not null)
                summary += $"\n停止位置：{result.FailedAddress}\n{result.Error}\n失败项可能已发送；未自动回滚。请重新读取 PLC 后核对。";
            await DisplayAlertAsync(result.Failed == 0 ? "批量写入完成" : "批量写入已停止", summary, "确定");
        }
        catch (Exception ex) { await DisplayAlertAsync("未开始批量写入", $"{ex.Message}\n没有发送本次批量写入。", "确定"); }
    }

    private async Task<bool> ConfirmBatchWriteAsync(BatchWritePlan plan)
    {
        var confirmation = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var modal = new ContentPage { Title = "确认数值批量写入", BackgroundColor = Color.FromArgb("#E9EFED") };
        var list = new VerticalStackLayout { Spacing = 8, Padding = new Thickness(0, 8) };
        for (var index = 0; index < plan.Entries.Count; index++)
        {
            var entry = plan.Entries[index];
            list.Children.Add(new Label
            {
                Text = $"{index + 1}. {entry.Definition.Name}  {entry.Definition.Address}  {entry.Definition.DataType.ToString().ToUpperInvariant()}  ←  {entry.Value}",
                FontSize = 14, LineBreakMode = LineBreakMode.WordWrap,
                TextColor = Color.FromArgb("#20342F")
            });
        }

        var cancel = new Button { Text = "取消", BackgroundColor = Color.FromArgb("#647570"), TextColor = Colors.White };
        var write = new Button { Text = $"确认写入 {plan.Entries.Count} 条", BackgroundColor = Color.FromArgb("#176B62"), TextColor = Colors.White };
        var actions = new Grid { ColumnDefinitions = new ColumnDefinitionCollection
        {
            new ColumnDefinition { Width = GridLength.Star }, new ColumnDefinition { Width = GridLength.Star }
        }, ColumnSpacing = 10 };
        actions.Add(cancel); actions.Add(write); Grid.SetColumn(write, 1);
        var layout = new Grid { Padding = new Thickness(16, 18), RowDefinitions = new RowDefinitionCollection
        {
            new RowDefinition { Height = GridLength.Auto }, new RowDefinition { Height = GridLength.Star },
            new RowDefinition { Height = GridLength.Auto }
        }, RowSpacing = 12 };
        var header = new VerticalStackLayout
        {
            Spacing = 6,
            Children =
            {
                new Label { Text = $"PLC {plan.Connection.IpAddress}:{plan.Connection.Port}  |  待写 {plan.Entries.Count} 条", FontSize = 17,
                    FontAttributes = FontAttributes.Bold, TextColor = Color.FromArgb("#20342F") },
                new Label { Text = $"本页勾选 {plan.SelectedCount} 条，空值跳过 {plan.EmptyCount} 条。未勾选项不写入；其他筛选下已勾选的项也计入清单。",
                    FontSize = 13, TextColor = Color.FromArgb("#44534F") },
                new Label { Text = "逐条发送并回读；异常即停止，已写入项不自动回滚。请核对现场安全条件。",
                    FontSize = 13, TextColor = Color.FromArgb("#A14232") }
            }
        };
        layout.Add(header); Grid.SetRow(header, 0);
        var scroll = new ScrollView { Content = list };
        layout.Add(scroll); Grid.SetRow(scroll, 1);
        layout.Add(actions); Grid.SetRow(actions, 2);
        modal.Content = layout;
        var confirmed = false;
        modal.Disappearing += (_, _) => { if (!confirmed) confirmation.TrySetResult(false); };
        cancel.Clicked += async (_, _) => await modal.Navigation.PopModalAsync();
        write.Clicked += async (_, _) =>
        {
            write.IsEnabled = false;
            confirmed = true;
            await modal.Navigation.PopModalAsync();
            confirmation.TrySetResult(true);
        };
        await Navigation.PushModalAsync(new NavigationPage(modal));
        return await confirmation.Task;
    }

    private async void OnEditRowClicked(object? sender, EventArgs args)
    {
        if ((sender as BindableObject)?.BindingContext is not RegisterRowViewModel row) return;
        var name = await DisplayPromptAsync("编辑点位", "自定义名称", "下一步", "取消", initialValue: row.Name);
        if (name is null) return;
        var address = await DisplayPromptAsync("编辑点位", "PLC 地址", "保存", "取消", initialValue: row.Address);
        if (address is null) return;
        var group = await DisplayPromptAsync("编辑点位", "可选分组", "保存", "取消", initialValue: row.Definition.Group);
        if (group is null) return;
        try
        {
            var parsed = PlcAddress.Parse(address);
            if (_ioPage != (parsed.Area is PlcArea.Input or PlcArea.Output) || (_ioPage && !parsed.IsBit))
                throw new ArgumentException("地址不属于当前页面支持的区域。");
            parsed.WidthFor(row.DataType);
            var updated = row.Definition with
            {
                Name = name.Trim(), Group = group.Trim(),
                Address = address.Trim().ToUpperInvariant(),
                WriteEnabled = (parsed.Area is PlcArea.Variable or PlcArea.Memory or PlcArea.Output) && row.Definition.WriteEnabled
            };
            if (!await ConfirmSameAddressDifferentTypesAsync([updated])) return;
            await _session.UpdateRegisterAsync(row, updated, _ioPage);
            RefreshRows();
        }
        catch (Exception ex) { await DisplayAlertAsync("无法保存", ex.Message, "确定"); }
    }

    private async void OnToggleQWriteClicked(object? sender, EventArgs args)
    {
        if ((sender as BindableObject)?.BindingContext is not RegisterRowViewModel row) return;
        var enable = !row.WriteEnabled;
        if (enable && !await DisplayAlertAsync("启用写入权限", $"允许 APP 写入 {row.Address}。写入可能立即影响现场设备，确认启用？", "启用", "取消")) return;
        try { await _session.SetWritePermissionAsync(row, enable, _ioPage); }
        catch (Exception ex) { await DisplayAlertAsync("权限更新失败", ex.Message, "确定"); }
    }

    private void OnSignedClicked(object? sender, EventArgs args)
    {
        if ((sender as BindableObject)?.BindingContext is RegisterRowViewModel row) row.SetSignedMode(true);
    }

    private void OnUnsignedClicked(object? sender, EventArgs args)
    {
        if ((sender as BindableObject)?.BindingContext is RegisterRowViewModel row) row.SetSignedMode(false);
    }

    private void OnFilterChanged(object? sender, EventArgs args)
    {
        if (!_initialized || _resettingFilters) return;
        _areaFilter = AreaPicker.SelectedItem as string ?? "全部";
        RefreshRows();
    }

    private void RefreshRows()
    {
        if (!_initialized) return;
        IEnumerable<RegisterRowViewModel> rows = CurrentRows;
        var query = SearchEntry.Text?.Trim();
        if (!string.IsNullOrEmpty(query))
            rows = rows.Where(x => x.Name.Contains(query, StringComparison.OrdinalIgnoreCase) || x.Address.Contains(query, StringComparison.OrdinalIgnoreCase));
        rows = rows.Where(MatchesArea);
        var selectedType = TypeFilterPicker.SelectedItem as string;
        if (!string.IsNullOrEmpty(selectedType) && selectedType != "全部类型")
            rows = rows.Where(x => x.TypeName == selectedType);
        rows = AccessFilterPicker.SelectedItem switch
        {
            "只读" => rows.Where(x => !x.IsWritable),
            "读写" => rows.Where(x => x.IsWritable),
            _ => rows
        };
        var filtered = rows.ToArray();
        var byId = filtered.ToDictionary(x => x.Id);
        rows = SortPicker.SelectedIndex switch
        {
            1 => filtered.OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase),
            2 => filtered.OrderBy(x => x.Definition.SortOrder).ThenBy(x => x.Definition.CreatedAt),
            _ => PlcAddressRules.SortByAddress(filtered.Select(x => x.Definition)).Select(definition => byId[definition.Id])
        };
        _visibleRows.Clear();
        foreach (var row in rows) _visibleRows.Add(row);
        _selectingAll = false;
        SelectAllToolbarItem.Text = "筛选全选";
        RefreshSelectionCount();
        RefreshFilterButton();
    }

    private bool MatchesArea(RegisterRowViewModel row)
    {
        if (_areaFilter == "全部") return true;
        var address = PlcAddress.Parse(row.Address);
        if (_ioPage)
            return _areaFilter switch { "输入 I" => address.Area == PlcArea.Input, "输出 Q" => address.Area == PlcArea.Output, _ => true };
        return _areaFilter switch
        {
            "V 位" => address.Area == PlcArea.Variable && address.IsBit,
            "V 字节" => address.Prefix == "VB",
            "V 字" => address.Prefix == "VW",
            "V 双字" => address.Prefix == "VD",
            "M 位" => address.Area == PlcArea.Memory && address.IsBit,
            "M 字节" => address.Prefix == "MB",
            "M 双字" => address.Prefix == "MD",
            "AIW" => address.Area == PlcArea.AnalogInput,
            _ => true
        };
    }

    private async Task<PlcDataType?> SelectDataTypeAsync(string prefix)
    {
        var types = prefix switch
        {
            "VB" or "MB" => new[] { PlcDataType.Byte, PlcDataType.SByte },
            "VW" or "AIW" => new[] { PlcDataType.Word, PlcDataType.Int, PlcDataType.UInt },
            "VD" or "MD" => new[] { PlcDataType.DWord, PlcDataType.DInt, PlcDataType.UDInt, PlcDataType.Real, PlcDataType.LInt, PlcDataType.ULInt },
            _ => []
        };
        if (types.Length == 0) return PlcDataType.Bool;
        var labels = types.Select(x => x.ToString().ToUpperInvariant()).ToArray();
        var selected = await DisplayActionSheetAsync("选择数据类型", "取消", null, labels);
        return Enum.TryParse<PlcDataType>(selected, true, out var type) ? type : null;
    }

    private void OnSessionChanged(object? sender, PropertyChangedEventArgs args) => MainThread.BeginInvokeOnMainThread(RefreshStatus);

    private void OnWifiChanged() => MainThread.BeginInvokeOnMainThread(() =>
    {
        if (_initialized) RefreshLocalIp();
    });

    private void RefreshStatus()
    {
        StatusLabel.Text = _session.Status;
        FreshnessLabel.Text = _session.FreshnessText;
        StatusLabel.TextColor = _session.Connected ? Color.FromArgb("#176B62") : Color.FromArgb("#C36C42");
    }

    private void StartPolling()
    {
        if (_pollCancellation is not null) return;
        _pollCancellation = new CancellationTokenSource();
        _ = PollLoopAsync(_pollCancellation.Token);
    }

    private void StopPolling()
    {
        var cancellation = _pollCancellation;
        _pollCancellation = null;
        cancellation?.Cancel();
        cancellation?.Dispose();
    }

    private async Task PollLoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(Math.Max(200, _session.Connection.PollIntervalMilliseconds), cancellationToken);
                if (_monitoringRequested && !_session.Busy)
                {
                    var selected = _selectedOnlyRequested
                        ? CurrentRows.Where(row => row.Selected).Select(row => row.Id).ToArray() : [];
                    if (_selectedOnlyRequested && selected.Length == 0)
                    {
                        RefreshSelectionCount();
                        return;
                    }
                    if (!_session.Connected) await _session.TestConnectionAsync(cancellationToken);
                    if (_selectedOnlyRequested)
                        await _session.ReadSelectedAsync(_ioPage, selected, cancellationToken);
                    else if (CurrentRows.Count > 0)
                        await _session.ReadAsync(_ioPage, cancellationToken);
                }
            }
            catch (OperationCanceledException) { return; }
            catch (NotSupportedException ex) when (_selectedOnlyRequested)
            {
                _selectedOnlyRequested = false;
                _monitoringRequested = false;
                StopPolling();
                RefreshSelectionCount();
                if (IsVisible) await DisplayAlertAsync("循环已停止", ex.Message, "确定");
                return;
            }
            catch { }
        }
    }
}
