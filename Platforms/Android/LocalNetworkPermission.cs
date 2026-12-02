using Microsoft.Maui.ApplicationModel;

namespace PlcRegisterTool;

public sealed class LocalNetworkPermission : Permissions.BasePlatformPermission
{
    public override (string androidPermission, bool isRuntime)[] RequiredPermissions =>
    [
        ("android.permission.ACCESS_LOCAL_NETWORK", true)
    ];
}
