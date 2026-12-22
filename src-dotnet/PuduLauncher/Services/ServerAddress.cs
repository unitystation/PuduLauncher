using System.Net;

namespace PuduLauncher.Services;

public static class ServerAddress
{
    public static bool IsValid(string address)
    {
        return Uri.CheckHostName(address) == UriHostNameType.Dns || IPAddress.TryParse(address, out _);
    }
}
