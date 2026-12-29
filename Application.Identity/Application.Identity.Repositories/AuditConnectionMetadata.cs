using System.Data;
using System.Net;
using System.Net.Sockets;
using Microsoft.Data.SqlClient;

namespace Application.Identity.Repositories;

internal static class AuditConnectionMetadata
{
    public static void Add(SqlCommand command, IHttpContextAccessor? accessor, int statusCode, string? reason = null)
    {
        var context = accessor?.HttpContext;
        var ua = Bound(context?.Request.Headers.UserAgent.ToString(), 1024);
        var ip = context?.Connection.RemoteIpAddress;
        if (ip?.IsIPv4MappedToIPv6 == true) ip = ip.MapToIPv4();
        AddString(command, "DeviceType", 20, context is null ? null : ua is null ? "Unknown" : Device(ua));
        AddString(command, "Browser", 50, context is null ? null : ua is null ? "Unknown" : Browser(ua));
        AddString(command, "OperatingSystem", 50, context is null ? null : ua is null ? "Unknown" : OperatingSystem(ua));
        AddString(command, "IpAddress", 45, ip?.ToString());
        AddString(command, "ApplicationHost", 253, Bound(context?.Request.Host.Host, 253));
        AddString(command, "Location", 20, context is null ? null : IsPrivate(ip) ? "Local/private" : "Unavailable");
        AddString(command, "Outcome", 20, statusCode < 400 ? "Success" : "Failure");
        AddString(command, "Reason", 50, reason);
        AddString(command, "CorrelationId", 100, Bound(context?.TraceIdentifier, 100));
    }

    private static void AddString(SqlCommand command, string name, int length, string? value) =>
        command.Parameters.Add("@Audit" + name, SqlDbType.NVarChar, length).Value = (object?)value ?? DBNull.Value;

    private static string? Bound(string? value, int length) => string.IsNullOrWhiteSpace(value) ? null : value[..Math.Min(value.Length, length)];
    private static bool Has(string value, string part) => value.Contains(part, StringComparison.OrdinalIgnoreCase);
    private static string Device(string ua) => Has(ua, "ipad") || Has(ua, "tablet") || (Has(ua, "android") && !Has(ua, "mobile")) ? "Tablet"
        : Has(ua, "mobile") || Has(ua, "iphone") ? "Mobile"
        : Has(ua, "curl/") || Has(ua, "postman") || Has(ua, "httpclient") || Has(ua, "python-requests") ? "API client"
        : Has(ua, "windows") || Has(ua, "macintosh") || Has(ua, "linux") ? "Desktop" : "Unknown";
    private static string Browser(string ua) => Has(ua, "edg/") ? "Edge" : Has(ua, "opr/") ? "Opera" : Has(ua, "firefox/") || Has(ua, "fxios/") ? "Firefox"
        : Has(ua, "chrome/") || Has(ua, "crios/") ? "Chrome" : Has(ua, "safari/") && Has(ua, "version/") ? "Safari" : "Unknown";
    private static string OperatingSystem(string ua) => Has(ua, "android") ? "Android" : Has(ua, "iphone") || Has(ua, "ipad") ? "iOS"
        : Has(ua, "windows") ? "Windows" : Has(ua, "mac os") || Has(ua, "macintosh") ? "macOS" : Has(ua, "linux") ? "Linux" : "Unknown";
    private static bool IsPrivate(IPAddress? ip)
    {
        if (ip is null) return false;
        if (IPAddress.IsLoopback(ip)) return true;
        var bytes = ip.GetAddressBytes();
        if (ip.AddressFamily == AddressFamily.InterNetwork)
            return bytes[0] == 10 || (bytes[0] == 172 && bytes[1] is >= 16 and <= 31)
                || (bytes[0] == 192 && bytes[1] == 168) || (bytes[0] == 169 && bytes[1] == 254);
        return ip.AddressFamily == AddressFamily.InterNetworkV6 && ((bytes[0] & 0xfe) == 0xfc || ip.IsIPv6LinkLocal);
    }
}
