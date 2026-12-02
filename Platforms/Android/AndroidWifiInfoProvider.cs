using System.Net;
using Android.Content;
using Android.Net;
using Java.Net;
using Microsoft.Maui.ApplicationModel;
using PlcRegisterTool.Core.Models;
using PlcRegisterTool.Services;

namespace PlcRegisterTool;

public sealed class AndroidWifiInfoProvider : ConnectivityManager.NetworkCallback, ILocalWifiInfoProvider
{
    private readonly ConnectivityManager _connectivity =
        (ConnectivityManager)(Platform.AppContext.GetSystemService(Context.ConnectivityService)
            ?? throw new InvalidOperationException("Connectivity service is unavailable."));
    private Network? _currentNetwork;
    private WifiSubnet? _current;

    public event Action? Changed;

    public AndroidWifiInfoProvider()
    {
        var request = new NetworkRequest.Builder().AddTransportType(TransportType.Wifi)?.Build()
            ?? throw new InvalidOperationException("Wi-Fi network request could not be built.");
        _connectivity.RegisterNetworkCallback(request, this);
    }

    public WifiSubnet? GetCurrentWifi()
    {
        if (_current is not null) return _current;
        var active = _connectivity.ActiveNetwork;
        return active is not null && _connectivity.GetNetworkCapabilities(active)?.HasTransport(TransportType.Wifi) == true
            ? Parse(_connectivity.GetLinkProperties(active))
            : null;
    }

    public override void OnLinkPropertiesChanged(Network network, LinkProperties properties)
    {
        var details = Parse(properties);
        MainThread.BeginInvokeOnMainThread(() =>
        {
            _currentNetwork = network;
            _current = details;
            Changed?.Invoke();
        });
    }

    public override void OnLost(Network network)
    {
        MainThread.BeginInvokeOnMainThread(() =>
        {
            if (!network.Equals(_currentNetwork)) return;
            _currentNetwork = null;
            _current = null;
            Changed?.Invoke();
        });
    }

    private static WifiSubnet? Parse(LinkProperties? properties)
    {
        var ipv4 = properties?.LinkAddresses.FirstOrDefault(address => address.Address is Inet4Address);
        var text = ipv4?.Address?.HostAddress;
        return text is not null && IPAddress.TryParse(text, out var ip)
            ? new WifiSubnet(ip.ToString(), ipv4!.PrefixLength)
            : null;
    }
}
