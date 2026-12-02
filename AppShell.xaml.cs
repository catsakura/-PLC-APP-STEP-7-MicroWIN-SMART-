namespace PlcRegisterTool;

public partial class AppShell : Shell
{
    public AppShell(Services.AppSession session, Services.ILocalWifiInfoProvider wifi,
        Core.Services.PlcDiscoveryService discovery)
    {
        InitializeComponent();

        var tabs = new TabBar();
        var registers = new Tab { Title = "寄存器" };
        registers.Items.Add(new ShellContent
        {
            Title = "V / M / AIW",
            ContentTemplate = new DataTemplate(() => new MainPage(session, false, wifi, discovery))
        });
        var io = new Tab { Title = "I/O 点位" };
        io.Items.Add(new ShellContent
        {
            Title = "I / Q",
            ContentTemplate = new DataTemplate(() => new MainPage(session, true, wifi, discovery))
        });
        tabs.Items.Add(registers);
        tabs.Items.Add(io);
        Items.Add(tabs);
    }
}
