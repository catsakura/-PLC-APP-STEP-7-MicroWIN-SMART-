using Microsoft.Extensions.Logging;
using PlcRegisterTool.Core.Services;
using PlcRegisterTool.Services;

namespace PlcRegisterTool;

public static class MauiProgram
{
    public static MauiApp CreateMauiApp()
    {
        var builder = MauiApp.CreateBuilder();
        builder
            .UseMauiApp<App>()
            .ConfigureFonts(fonts =>
            {
                fonts.AddFont("OpenSans-Regular.ttf", "OpenSansRegular");
                fonts.AddFont("OpenSans-Semibold.ttf", "OpenSansSemibold");
            });

        builder.Services.AddSingleton<IConfigurationStore>(_ => new JsonConfigurationStore(
            Path.Combine(FileSystem.AppDataDirectory, "register-config.json")));
        builder.Services.AddSingleton<IPlcTransport, S7PlcTransport>();
        builder.Services.AddSingleton<PlcController>();
        builder.Services.AddSingleton<ILocalWifiInfoProvider, AndroidWifiInfoProvider>();
        builder.Services.AddSingleton<IPlcDiscoveryProbe, S7PlcDiscoveryProbe>();
        builder.Services.AddSingleton<PlcDiscoveryService>();
        builder.Services.AddSingleton<AppSession>();
        builder.Services.AddSingleton<AppShell>();

#if DEBUG
        builder.Logging.AddDebug();
#endif

        return builder.Build();
    }
}
