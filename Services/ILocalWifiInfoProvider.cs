using PlcRegisterTool.Core.Models;

namespace PlcRegisterTool.Services;

public interface ILocalWifiInfoProvider
{
    event Action? Changed;
    WifiSubnet? GetCurrentWifi();
}
