using System.Buffers;
using System.Buffers.Text;
using System.Security.Principal;
using CliWrap;
using CliWrap.Buffered;

namespace ServiceLib.Common;

public partial class Utils
{
    private static readonly string _tag = "Utils";

    static Utils()
    {
        if (Regex.CacheSize < 64)
        {
            Regex.CacheSize = 64;
        }
    }

    #region Conversion Functions

    /// <summary>
    /// Convert to comma-separated string
    /// </summary>
    /// <param name="lst"></param>
    /// <param name="wrap"></param>
    /// <returns></returns>
    public static string List2String(List<string>? lst, bool wrap = false)
    {
        if (lst == null || lst.Count == 0)
        {
            return string.Empty;
        }

        var separator = wrap ? "," + Environment.NewLine : ",";

        try
        {
            return string.Join(separator, lst);
        }
        catch (Exception ex)
        {
            Logging.SaveLog(_tag, ex);
            return string.Empty;
        }
    }

    /// <summary>
    /// Comma-separated string
    /// </summary>
    /// <param name="str"></param>
    /// <returns></returns>
    public static List<string>? String2List(string? str)
    {
        if (string.IsNullOrWhiteSpace(str))
        {
            return null;
        }

        try
        {
            str = str.ReplaceLineBreaks(string.Empty);
            return new List<string>(str.Split(',', StringSplitOptions.RemoveEmptyEntries));
        }
        catch (Exception ex)
        {
            Logging.SaveLog(_tag, ex);
            return null;
        }
    }

    /// <summary>
    /// Comma-separated string, sorted and then converted to List
    /// </summary>
    /// <param name="str"></param>
    /// <returns></returns>
    public static List<string>? String2ListSorted(string str)
    {
        var lst = String2List(str);
        lst?.Sort();
        return lst;
    }

    /// <summary>
    /// Base64 Encode
    /// </summary>
    /// <param name="plainText"></param>
    /// <param name="removePadding"></param>
    /// <returns></returns>
    public static string Base64Encode(string plainText, bool removePadding = false)
    {
        try
        {
            var plainTextBytes = Encoding.UTF8.GetBytes(plainText);
            var base64 = Convert.ToBase64String(plainTextBytes);
            if (removePadding)
            {
                base64 = base64.TrimEnd('=');
            }
            return base64;
        }
        catch (Exception ex)
        {
            Logging.SaveLog(_tag, ex);
        }

        return string.Empty;
    }

    /// <summary>
    /// Base64 Decode
    /// </summary>
    /// <param name="plainText"></param>
    /// <returns></returns>
    public static string Base64Decode(string? plainText)
    {
        return TryBase64Decode(plainText, out var decoded) ? decoded : string.Empty;
    }

    internal static bool TryBase64Decode(string? plainText, out string decoded)
    {
        decoded = string.Empty;
        if (plainText.IsNullOrEmpty())
        {
            return false;
        }

        var span = plainText.AsSpan().Trim().TrimStart('\uFEFF').Trim();
        if (span.IsEmpty)
        {
            return false;
        }

        var rentedChars = ArrayPool<char>.Shared.Rent(span.Length + 4);
        byte[]? rentedBytes = null;
        try
        {
            var cleanLen = 0;
            for (var i = 0; i < span.Length; i++)
            {
                var c = span[i];
                if (c is ' ' or '\t' or '\r' or '\n')
                {
                    continue;
                }

                var mapped = c switch
                {
                    '_' => '/',
                    '-' => '+',
                    _ => c,
                };

                if (!((mapped is >= 'A' and <= 'Z')
                      || (mapped is >= 'a' and <= 'z')
                      || (mapped is >= '0' and <= '9')
                      || mapped is '+' or '/' or '='))
                {
                    return false;
                }

                rentedChars[cleanLen++] = mapped;
            }

            if (cleanLen == 0)
            {
                return false;
            }

            var rem = cleanLen % 4;
            if (rem == 1)
            {
                return false;
            }
            if (rem > 0)
            {
                var pad = 4 - rem;
                for (var p = 0; p < pad; p++)
                {
                    rentedChars[cleanLen++] = '=';
                }
            }

            var maxBytes = (cleanLen / 4) * 3;
            rentedBytes = ArrayPool<byte>.Shared.Rent(Math.Max(1, maxBytes));
            if (!Convert.TryFromBase64Chars(rentedChars.AsSpan(0, cleanLen), rentedBytes, out var bytesWritten))
            {
                return false;
            }

            decoded = bytesWritten == 0
                ? string.Empty
                : Encoding.UTF8.GetString(rentedBytes, 0, bytesWritten);
            return true;
        }
        catch (Exception ex)
        {
            Logging.SaveLog(_tag, ex);
            return false;
        }
        finally
        {
            ArrayPool<char>.Shared.Return(rentedChars);
            if (rentedBytes is not null)
            {
                ArrayPool<byte>.Shared.Return(rentedBytes);
            }
        }
    }

    public static string ToString(object? obj)
    {
        try
        {
            return obj?.ToString() ?? string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }

    public static string HumanFy(long amount)
    {
        if (amount <= 0)
        {
            return $"{amount:f1} B";
        }

        string[] units = ["KB", "MB", "GB", "TB", "PB"];
        var unitIndex = 0;
        double size = amount;

        // Loop and divide by 1024 until a suitable unit is found
        while (size >= 1024 && unitIndex < units.Length - 1)
        {
            size /= 1024;
            unitIndex++;
        }

        return $"{size:f1} {units[unitIndex]}";
    }

    public static string UrlEncode(string url)
    {
        return Uri.EscapeDataString(url);
    }

    public static string UrlDecode(string url)
    {
        return Uri.UnescapeDataString(url);
    }

    public static NameValueCollection ParseQueryString(string query)
    {
        var result = new NameValueCollection(StringComparer.OrdinalIgnoreCase);
        if (query.IsNullOrEmpty() || query.Length <= 1)
        {
            return result;
        }

        var querySpan = query.AsSpan(1);
        foreach (var range in querySpan.Split('&'))
        {
            var part = querySpan[range];
            if (part.IsEmpty)
            {
                continue;
            }

            // Split on the FIRST '=' only: RFC 3986 lists '=' among the sub-delimiters a query
            // value may carry, so everything after the first one belongs to the value.
            var eqIdx = part.IndexOf('=');
            if (eqIdx < 0)
            {
                continue;
            }

            var keySpan = part[..eqIdx];
            var valSpan = part[(eqIdx + 1)..];

            var key = keySpan.Contains('%')
                ? Uri.UnescapeDataString(keySpan.ToString())
                : keySpan.ToString();
            var val = valSpan.Contains('%')
                ? Uri.UnescapeDataString(valSpan.ToString())
                : valSpan.ToString();

            if (result[key] is null)
            {
                result.Add(key, val);
            }
        }

        return result;
    }

    public static string GetMd5(string str)
    {
        if (string.IsNullOrEmpty(str))
        {
            return string.Empty;
        }

        try
        {
            var byteOld = Encoding.UTF8.GetBytes(str);
            var byteNew = MD5.HashData(byteOld);
            StringBuilder sb = new(32);
            foreach (var b in byteNew)
            {
                sb.Append(b.ToString("x2"));
            }

            return sb.ToString();
        }
        catch (Exception ex)
        {
            Logging.SaveLog(_tag, ex);
            return string.Empty;
        }
    }

    /// <summary>
    /// idn to idc
    /// </summary>
    /// <param name="url"></param>
    /// <returns></returns>
    public static string GetPunycode(string url)
    {
        if (url.IsNullOrEmpty())
        {
            return url;
        }

        try
        {
            Uri uri = new(url);
            if (uri.Host == uri.IdnHost || uri.Host == $"[{uri.IdnHost}]")
            {
                return url;
            }
            else
            {
                return url.Replace(uri.Host, uri.IdnHost);
            }
        }
        catch
        {
            return url;
        }
    }

    public static bool IsBase64String(string? plainText)
    {
        if (plainText.IsNullOrEmpty())
        {
            return false;
        }

        return Base64.IsValid(plainText.AsSpan());
    }

    public static string Convert2Comma(string text)
    {
        if (text.IsNullOrEmpty())
        {
            return text;
        }

        return text.Replace("，", ",")
                    .Replace(" ", "")
                    .ReplaceLineBreaks(",");
    }

    public static string ParseProcess(string text)
    {
        if (text.IsNullOrEmpty())
        {
            return string.Empty;
        }
        if (text.StartsWith('"'))
        {
            text = text[1..];
        }
        if (text.EndsWith('"'))
        {
            text = text[..^1];
        }
        return List2String(text.Replace("，", ",")
            .Replace("\\", "/")
            .ReplaceLineBreaks(",")
            .Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(x => x.TrimEx())
            .Where(x => x.IsNotEmpty())
            .ToList());
    }

    public static List<string> GetEnumNames<TEnum>() where TEnum : struct, Enum
    {
        return Enum.GetValues<TEnum>()
            .Select(e => e.ToString())
            .ToList();
    }

    public static Dictionary<string, List<string>> ParseHostsToDictionary(string? hostsContent)
    {
        var userHostsMap = new Dictionary<string, List<string>>();
        if (hostsContent.IsNullOrEmpty())
        {
            return userHostsMap;
        }

        foreach (var rawLine in hostsContent.AsSpan().EnumerateLines())
        {
            var line = rawLine.Trim();
            if (line.IsEmpty || line[0] == '#')
            {
                continue;
            }

            string? key = null;
            List<string>? values = null;
            var remaining = line;
            while (!remaining.IsEmpty)
            {
                var wsIdx = remaining.IndexOfAny(' ', '\t');
                ReadOnlySpan<char> token;
                if (wsIdx < 0)
                {
                    token = remaining;
                    remaining = default;
                }
                else
                {
                    token = remaining[..wsIdx];
                    remaining = remaining[(wsIdx + 1)..].TrimStart(" \t");
                }

                if (token.IsEmpty)
                {
                    continue;
                }

                if (key is null)
                {
                    key = token.ToString();
                }
                else
                {
                    if (values is null && !userHostsMap.TryGetValue(key, out values))
                    {
                        values = [];
                        userHostsMap[key] = values;
                    }
                    values.Add(token.ToString());
                }
            }
        }

        return userHostsMap;
    }

    [GeneratedRegex(@"^(?:([a-zA-Z][a-zA-Z0-9+.-]*):/{2,})?([^/?#]+)([^?#]*)?.*$", RegexOptions.CultureInvariant)]
    private static partial Regex NonStandardUrlRegex();

    /// <summary>
    /// Parse a possibly non-standard URL into scheme, domain, port, and path.
    /// If parsing fails, the entire input is returned as domain, and others are empty or zero.
    /// </summary>
    /// <param name="url">Input URL or string</param>
    /// <returns>(domain, scheme, port, path)</returns>
    public static (string domain, string scheme, int port, string path) ParseUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return ("", "", 0, "");
        }

        // 1. First, try to parse using the standard Uri class.
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && !string.IsNullOrEmpty(uri.Host))
        {
            var scheme = uri.Scheme;
            var domain = uri.Host;
            var port = uri.IsDefaultPort ? 0 : uri.Port;
            var path = uri.PathAndQuery;
            return (domain, scheme, port, path);
        }

        // 2. Try to handle more general cases with a regular expression, including non-standard schemes.
        // This regex captures the scheme (optional), authority (host+port), and path (optional).
        var match = NonStandardUrlRegex().Match(url);

        if (match.Success)
        {
            var scheme = match.Groups[1].Value;
            var authority = match.Groups[2].Value;
            var path = match.Groups[3].Value;

            // Remove userinfo from the authority part.
            var atIndex = authority.LastIndexOf('@');
            if (atIndex > 0)
            {
                authority = authority.Substring(atIndex + 1);
            }

            var (domain, port) = ParseAuthority(authority);

            // If the parsed domain is empty, it means the authority part is malformed, so trigger the fallback.
            if (!string.IsNullOrEmpty(domain))
            {
                return (domain, scheme, port, path);
            }
        }

        // 3. If all of the above fails, execute the final fallback strategy.
        return (url, "", 0, "");
    }

    /// <summary>
    /// Helper function to parse domain and port from the authority part, with correct handling for IPv6.
    /// </summary>
    private static (string domain, int port) ParseAuthority(string authority)
    {
        if (string.IsNullOrEmpty(authority))
        {
            return ("", 0);
        }

        var port = 0;
        var domain = authority;

        // Handle IPv6 addresses, e.g., "[2001:db8::1]:443"
        if (authority.StartsWith('[') && authority.Contains(']'))
        {
            var closingBracketIndex = authority.LastIndexOf(']');
            if (closingBracketIndex < authority.Length - 1 && authority[closingBracketIndex + 1] == ':')
            {
                // Port exists
                var portSpan = authority.AsSpan(closingBracketIndex + 2);
                if (int.TryParse(portSpan, out var portNum))
                {
                    port = portNum;
                }
                domain = authority[..(closingBracketIndex + 1)];
            }
            else
            {
                // No port
                domain = authority;
            }
        }
        else // Handle IPv4 or domain names
        {
            var lastColonIndex = authority.LastIndexOf(':');
            // Ensure there are digits after the colon and that this colon is not part of an IPv6 address:
            // an IPv6 address without brackets has more than one colon and cannot carry a port.
            if (lastColonIndex > 0 && lastColonIndex < authority.Length - 1
                && authority.IndexOf(':') == lastColonIndex)
            {
                var portSpan = authority.AsSpan(lastColonIndex + 1);
                var allDigits = true;
                for (var i = 0; i < portSpan.Length; i++)
                {
                    if (!char.IsDigit(portSpan[i]))
                    {
                        allDigits = false;
                        break;
                    }
                }
                if (allDigits && int.TryParse(portSpan, out var portNum))
                {
                    port = portNum;
                    domain = authority[..lastColonIndex];
                }
            }
        }

        return (domain, port);
    }

    public static string? DomainStrategy4Sbox(string? strategy)
    {
        if (strategy is null)
        {
            return null;
        }

        return strategy switch
        {
            _ when strategy.StartsWith("UseIPv6") => "prefer_ipv6",
            _ when strategy.StartsWith("UseIP") => "prefer_ipv4",
            _ when strategy.StartsWith("ForceIPv6") => "ipv6_only",
            _ when strategy.StartsWith("ForceIP") => "ipv4_only",
            _ => null
        };
    }

    public static List<(string, string)> ParseHeaders(string? headers)
    {
        var result = new List<(string, string)>();
        if (headers.IsNullOrEmpty())
        {
            return result;
        }
        var lines = headers.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
        foreach (var line in lines)
        {
            var parts = line.Split(new[] { ':' }, 2);
            if (parts.Length != 2)
            {
                continue;
            }
            var key = parts[0].Trim();
            var value = parts[1].Trim();
            if (!string.IsNullOrEmpty(key))
            {
                result.Add((key, value));
            }
        }
        return result;
    }

    #endregion Conversion Functions

    #region Data Checks

    /// <summary>
    /// Determine if the input is a number
    /// </summary>
    /// <param name="oText"></param>
    /// <returns></returns>
    public static bool IsNumeric(string oText)
    {
        return oText.All(char.IsNumber);
    }

    /// <summary>
    /// Validate if the domain address is valid
    /// </summary>
    /// <param name="domain"></param>
    public static bool IsDomain(string? domain)
    {
        if (domain.IsNullOrEmpty())
        {
            return false;
        }

        var ext = Path.GetExtension(domain);
        if (ext.IsNotEmpty()
            && ext[1..].ToLowerInvariant() is "json" or "txt" or "xml" or "cfg" or "ini" or "log" or "yaml" or "yml" or "toml")
        {
            return false;
        }

        return Uri.CheckHostName(domain) == UriHostNameType.Dns;
    }

    public static bool IsIpv6(string ip)
    {
        if (ip is not null && IPAddress.TryParse(ip.AsSpan().Trim(), out var address))
        {
            return address.AddressFamily switch
            {
                AddressFamily.InterNetwork => false,
                AddressFamily.InterNetworkV6 => true,
                _ => false,
            };
        }

        return false;
    }

    public static bool IsIpAddress(string? ip)
    {
        if (ip.IsNullOrEmpty())
        {
            return false;
        }

        var span = ip.AsSpan().Trim();

        // First, validate using built-in parser
        if (!IPAddress.TryParse(span, out var address))
        {
            return false;
        }

        // For IPv4: ensure it has exactly 3 dots (meaning 4 parts)
        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            return span.Count('.') == 3;
        }

        // For IPv6: TryParse is already strict enough
        return address.AddressFamily == AddressFamily.InterNetworkV6;
    }

    public static Uri? TryUri(string url)
    {
        try
        {
            return new Uri(url);
        }
        catch (UriFormatException)
        {
            return null;
        }
    }

    public static bool TryParseRange(string? input, int min, int max, out int from, out int to)
    {
        from = to = 0;
        if (string.IsNullOrWhiteSpace(input))
        {
            return true;
        }
        var parts = input.Split('-');
        if (parts.Length == 1)
        {
            if (!int.TryParse(parts[0], out from))
            {
                return false;
            }
            to = from;
            return from >= min && to <= max;
        }
        if (parts.Length != 2
            || !int.TryParse(parts[0], out from)
            || !int.TryParse(parts[1], out to))
        {
            return false;
        }
        return from >= min && to <= max && from <= to;
    }

    public static bool TryParseMaxSplit(string? input, int min, int max, out int from, out int to)
    {
        from = to = 0;
        if (string.IsNullOrWhiteSpace(input))
        {
            return true;
        }
        var parts = input.Split('-');
        if (parts.Length == 1)
        {
            if (!int.TryParse(parts[0], out from))
            {
                return false;
            }
            to = from;
            return from >= min && to <= max;
        }
        if (parts.Length != 2
            || !int.TryParse(parts[0], out from)
            || !int.TryParse(parts[1], out to))
        {
            return false;
        }
        return from >= min && to <= max && from <= to;
    }

    public static bool IsPrivateNetwork(string ip)
    {
        if (ip is not null && IPAddress.TryParse(ip.AsSpan().Trim(), out var address))
        {
            // Loopback address check (127.0.0.1 for IPv4, ::1 for IPv6)
            if (IPAddress.IsLoopback(address))
            {
                return true;
            }

            Span<byte> ipBytes = stackalloc byte[16];
            if (!address.TryWriteBytes(ipBytes, out _))
            {
                return false;
            }

            if (address.AddressFamily == AddressFamily.InterNetwork)
            {
                // IPv4 private address check
                return IsPrivateIpv4Bytes(ipBytes[0], ipBytes[1]);
            }
            else if (address.AddressFamily == AddressFamily.InterNetworkV6)
            {
                // IPv6 private address check
                // Link-local address fe80::/10
                if (ipBytes[0] == 0xfe && (ipBytes[1] & 0xc0) == 0x80)
                {
                    return true;
                }

                // Unique local address fc00::/7 (typically fd00::/8)
                if ((ipBytes[0] & 0xfe) == 0xfc)
                {
                    return true;
                }

                // Private portion in IPv4-mapped addresses ::ffff:0:0/96
                if (address.IsIPv4MappedToIPv6)
                {
                    return IsPrivateIpv4Bytes(ipBytes[12], ipBytes[13]);
                }
            }
        }

        return false;

        static bool IsPrivateIpv4Bytes(byte b0, byte b1)
        {
            return b0 == 10
                   || (b0 == 172 && b1 is >= 16 and <= 31)
                   || (b0 == 192 && b1 == 168);
        }
    }

    /// <summary>
    /// Regex match with a timeout guard. Filter patterns can come from user
    /// input or subscription content while the tested text (remarks, log
    /// messages) is attacker-influenced, so an evil pattern like (a+)+$
    /// would otherwise hang the caller (ReDoS). On timeout or invalid
    /// pattern, fail open (return true) so no node/message is silently
    /// dropped; the incident is logged.
    /// </summary>
    public static bool IsRegexMatch(string? input, string? pattern, int timeoutSeconds = 2)
    {
        if (pattern.IsNullOrEmpty())
        {
            return true;
        }
        if (input.IsNullOrEmpty())
        {
            return false;
        }
        try
        {
            return Regex.IsMatch(input, pattern, RegexOptions.None, TimeSpan.FromSeconds(timeoutSeconds));
        }
        catch (RegexMatchTimeoutException ex)
        {
            Logging.SaveLog("IsRegexMatch timeout", ex);
            return true;
        }
        catch (ArgumentException ex)
        {
            Logging.SaveLog("IsRegexMatch invalid pattern", ex);
            return true;
        }
    }

    #endregion Data Checks

    #region Speed Test

    private static bool PortInUse(int port)
    {
        try
        {
            var (lstIpEndPoints, lstTcpConns) = GetActiveNetworkInfo();

            if (lstIpEndPoints?.FindIndex(it => it.Port == port) >= 0)
            {
                return true;
            }

            if (lstTcpConns?.FindIndex(it => it.LocalEndPoint.Port == port) >= 0)
            {
                return true;
            }
        }
        catch (Exception ex)
        {
            Logging.SaveLog(_tag, ex);
        }

        return false;
    }

    public static int GetFreePort(int defaultPort)
    {
        try
        {
            if (!PortInUse(defaultPort))
            {
                return defaultPort;
            }

            TcpListener l = new(IPAddress.Loopback, 0);
            l.Start();
            var port = ((IPEndPoint)l.LocalEndpoint).Port;
            l.Stop();
            return port;
        }
        catch
        {
        }

        return 59090;
    }

    public static (List<IPEndPoint> endpoints, List<TcpConnectionInformation> connections) GetActiveNetworkInfo()
    {
        var endpoints = new List<IPEndPoint>();
        var connections = new List<TcpConnectionInformation>();

        try
        {
            var ipGlobalProperties = IPGlobalProperties.GetIPGlobalProperties();

            endpoints.AddRange(ipGlobalProperties.GetActiveTcpListeners());
            endpoints.AddRange(ipGlobalProperties.GetActiveUdpListeners());
            connections.AddRange(ipGlobalProperties.GetActiveTcpConnections());
        }
        catch (Exception ex)
        {
            Logging.SaveLog(_tag, ex);
        }

        return (endpoints, connections);
    }

    public static bool IsLocalIP(string ipAddress)
    {
        if (!IPAddress.TryParse(ipAddress, out var targetAddress))
        {
            return false;
        }

        return NetworkInterface.GetAllNetworkInterfaces()
               .SelectMany(ni => ni.GetIPProperties().UnicastAddresses)
               .Any(ua => ua.Address.Equals(targetAddress));
    }

    public static bool ContainsInterfaceName(string inInterfaceName)
    {
        return NetworkInterface.GetAllNetworkInterfaces()
            .Any(ni => ni.Name.Equals(inInterfaceName, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Whether the host holds a globally routable IPv6 address, that is one inside 2000::/3.
    /// Link-local and unique local addresses are excluded: they never reach the IPv6 internet,
    /// so a host holding only those has no IPv6 traffic that could bypass the tunnel, and no
    /// IPv6 path that traffic sent into the tunnel could come back out of.
    /// </summary>
    public static bool HasGlobalIPv6Address()
    {
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces()
                .Where(ni => ni.OperationalStatus == OperationalStatus.Up
                             && ni.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                .SelectMany(ni => ni.GetIPProperties().UnicastAddresses)
                .Any(ua => IsGlobalUnicastIPv6(ua.Address));
        }
        catch
        {
            return true;
        }
    }

    private static bool IsGlobalUnicastIPv6(IPAddress address)
    {
        if (address.AddressFamily != AddressFamily.InterNetworkV6)
        {
            return false;
        }

        // 2000::/3 is the only range currently assigned for global unicast, which leaves out
        // ::1, fe80::/10, fc00::/7 and ff00::/8 in a single test.
        Span<byte> ipBytes = stackalloc byte[16];
        return address.TryWriteBytes(ipBytes, out _) && (ipBytes[0] & 0xE0) == 0x20;
    }

    #endregion Speed Test

    #region Miscellaneous

    public static bool UpgradeAppExists(out string upgradeFileName)
    {
        upgradeFileName = Path.Combine(GetBaseDirectory(), GetExeName("AmazTool"));
        return File.Exists(upgradeFileName);
    }

    /// <summary>
    /// Get version
    /// </summary>
    /// <returns></returns>
    public static string GetVersion(bool blFull = true)
    {
        try
        {
            return blFull
                ? $"{Global.AppName} - V{GetVersionInfo()} - {RuntimeInformation.ProcessArchitecture}"
                : $"{Global.AppName}/{GetVersionInfo()}";
        }
        catch (Exception ex)
        {
            Logging.SaveLog(_tag, ex);
        }

        return Global.AppName;
    }

    public static string GetVersionInfo()
    {
        try
        {
            return Assembly.GetExecutingAssembly()?.GetName()?.Version?.ToString(3) ?? "0.0";
        }
        catch (Exception ex)
        {
            Logging.SaveLog(_tag, ex);
            return "0.0";
        }
    }

    public static string GetRuntimeInfo()
    {
        return $"{Utils.GetVersion()} | {Utils.StartupPath()} | {Utils.GetExePath()} | {Environment.OSVersion}";
    }

    /// <summary>
    /// GUID
    /// </summary>
    /// <returns></returns>
    public static string GetGuid(bool full = true)
    {
        try
        {
            if (full)
            {
                return Guid.NewGuid().ToString("D");
            }
            else
            {
                return BitConverter.ToInt64(Guid.NewGuid().ToByteArray(), 0).ToString();
            }
        }
        catch (Exception ex)
        {
            Logging.SaveLog(_tag, ex);
        }

        return string.Empty;
    }

    public static bool IsGuidByParse(string strSrc)
    {
        return Guid.TryParse(strSrc, out _);
    }

    private static Dictionary<string, string> GetSystemHosts(string hostFile)
    {
        var systemHosts = new Dictionary<string, string>();
        try
        {
            if (!File.Exists(hostFile))
            {
                return systemHosts;
            }
            var hosts = File.ReadAllText(hostFile).Replace("\r", "");
            var hostsList = hosts.Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries);

            foreach (var host in hostsList)
            {
                // Trim whitespace
                var line = host.Trim();

                // Skip comments and empty lines
                if (line.IsNullOrEmpty() || line.StartsWith("#"))
                {
                    continue;
                }

                // Strip inline comments
                var commentIndex = line.IndexOf('#');
                if (commentIndex >= 0)
                {
                    line = line.Substring(0, commentIndex).Trim();
                }
                if (line.IsNullOrEmpty())
                {
                    continue;
                }

                var hostItem = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                if (hostItem.Length < 2)
                {
                    continue;
                }

                var ipAddress = hostItem[0];
                var domain = hostItem[1];

                // Validate IP address
                if (!IsIpAddress(ipAddress))
                {
                    continue;
                }

                // Validate domain name
                if (domain.IsNullOrEmpty() || domain.Length > 255)
                {
                    continue;
                }

                systemHosts[domain] = ipAddress;
            }

            return systemHosts;
        }
        catch (Exception ex)
        {
            Logging.SaveLog(_tag, ex);
        }

        return systemHosts;
    }

    public static Dictionary<string, string> GetSystemHosts()
    {
        if (IsWindows())
        {
            var hosts = GetSystemHosts(@"C:\Windows\System32\drivers\etc\hosts");
            var hostsIcs = GetSystemHosts(@"C:\Windows\System32\drivers\etc\hosts.ics");

            foreach (var (key, value) in hostsIcs)
            {
                hosts[key] = value;
            }

            return hosts;
        }

        if (IsLinux() || IsMacOS())
        {
            return GetSystemHosts("/etc/hosts");
        }

        return new Dictionary<string, string>();
    }

    public static async Task<string?> GetCliWrapOutput(string filePath, string? arg, CancellationToken cancellationToken = default)
    {
        return await GetCliWrapOutput(filePath, arg != null ? new List<string>() { arg } : null, cancellationToken);
    }

    public static async Task<string?> GetCliWrapOutput(string filePath, IEnumerable<string>? args, CancellationToken cancellationToken = default)
    {
        try
        {
            var cmd = Cli.Wrap(filePath);
            if (args != null)
            {
                if (args.Count() == 1)
                {
                    cmd = cmd.WithArguments(args.First());
                }
                else
                {
                    cmd = cmd.WithArguments(args);
                }
            }

            var result = await cmd.ExecuteBufferedAsync(cancellationToken);
            if (result.IsSuccess)
            {
                return result.StandardOutput ?? "";
            }

            Logging.SaveLog(result.ToString() ?? "");
        }
        catch (Exception ex)
        {
            Logging.SaveLog("GetCliWrapOutput", ex);
        }

        return null;
    }

    #endregion Miscellaneous

    #region TempPath

    public static bool HasWritePermission()
    {
        try
        {
            var basePath = GetBaseDirectory();
            //When this file exists, it is equivalent to having no permission to read and write
            if (File.Exists(Path.Combine(basePath, "NotStoreConfigHere.txt")))
            {
                return false;
            }

            //Check if it is installed by Windows WinGet
            if (IsWindows() && basePath.Contains("WinGet"))
            {
                return false;
            }

            var tempPath = Path.Combine(basePath, "guiTemps");
            if (!Directory.Exists(tempPath))
            {
                Directory.CreateDirectory(tempPath);
            }
            var fileName = Path.Combine(tempPath, GetGuid());
            File.Create(fileName).Close();
            File.Delete(fileName);
        }
        catch (Exception)
        {
            return false;
        }

        return true;
    }

    public static string GetPath(string fileName)
    {
        var startupPath = StartupPath();
        if (fileName.IsNullOrEmpty())
        {
            return startupPath;
        }

        return Path.Combine(startupPath, fileName);
    }

    public static string GetBaseDirectory(string fileName = "")
    {
        return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, fileName);
    }

    public static string GetExePath()
    {
        return Environment.ProcessPath ?? Process.GetCurrentProcess().MainModule?.FileName ?? string.Empty;
    }

    public static string StartupPath()
    {
        if (Environment.GetEnvironmentVariable(Global.LocalAppData) == "1")
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "v2rayN");
        }

        return GetBaseDirectory();
    }

    public static string GetTempPath(string filename = "")
    {
        var tempPath = Path.Combine(StartupPath(), "guiTemps");
        if (!Directory.Exists(tempPath))
        {
            Directory.CreateDirectory(tempPath);
        }

        if (filename.IsNullOrEmpty())
        {
            return tempPath;
        }
        else
        {
            return Path.Combine(tempPath, filename);
        }
    }

    public static string GetBackupPath(string filename)
    {
        var tempPath = Path.Combine(StartupPath(), "guiBackups");
        if (!Directory.Exists(tempPath))
        {
            Directory.CreateDirectory(tempPath);
        }

        return Path.Combine(tempPath, filename);
    }

    public static string GetConfigPath(string filename = "")
    {
        var tempPath = Path.Combine(StartupPath(), "guiConfigs");
        if (!Directory.Exists(tempPath))
        {
            Directory.CreateDirectory(tempPath);
        }

        if (filename.IsNullOrEmpty())
        {
            return tempPath;
        }
        else
        {
            return Path.Combine(tempPath, filename);
        }
    }

    public static string GetBinPath(string filename, string? coreType = null)
    {
        var tempPath = Path.Combine(StartupPath(), "bin");
        if (!Directory.Exists(tempPath))
        {
            Directory.CreateDirectory(tempPath);
        }

        if (coreType != null)
        {
            tempPath = Path.Combine(tempPath, coreType.ToLower().ToString());
            if (!Directory.Exists(tempPath))
            {
                Directory.CreateDirectory(tempPath);
            }
        }

        if (filename.IsNullOrEmpty())
        {
            return tempPath;
        }
        else
        {
            return Path.Combine(tempPath, filename);
        }
    }

    public static string GetLogPath(string filename = "")
    {
        var tempPath = Path.Combine(StartupPath(), "guiLogs");
        if (!Directory.Exists(tempPath))
        {
            Directory.CreateDirectory(tempPath);
        }

        if (filename.IsNullOrEmpty())
        {
            return tempPath;
        }
        else
        {
            return Path.Combine(tempPath, filename);
        }
    }

    public static string GetFontsPath(string filename = "")
    {
        var tempPath = Path.Combine(StartupPath(), "guiFonts");
        if (!Directory.Exists(tempPath))
        {
            Directory.CreateDirectory(tempPath);
        }

        if (filename.IsNullOrEmpty())
        {
            return tempPath;
        }
        else
        {
            return Path.Combine(tempPath, filename);
        }
    }

    public static string GetBinConfigPath(string filename = "")
    {
        var tempPath = Path.Combine(StartupPath(), "binConfigs");
        if (!Directory.Exists(tempPath))
        {
            Directory.CreateDirectory(tempPath);
        }

        if (filename.IsNullOrEmpty())
        {
            return tempPath;
        }
        else
        {
            return Path.Combine(tempPath, filename);
        }
    }

    #endregion TempPath

    #region Platform

    [SupportedOSPlatformGuard("windows")]
    public static bool IsWindows() => OperatingSystem.IsWindows();

    [SupportedOSPlatformGuard("linux")]
    public static bool IsLinux() => OperatingSystem.IsLinux();

    [SupportedOSPlatformGuard("macos")]
    public static bool IsMacOS() => OperatingSystem.IsMacOS();

    [UnsupportedOSPlatformGuard("windows")]
    public static bool IsNonWindows() => !OperatingSystem.IsWindows();

    public static string GetExeName(string name)
    {
        if (name.IsNullOrEmpty() || IsNonWindows())
        {
            return name;
        }

        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            return name;
        }
        else
        {
            return $"{name}.exe";
        }
    }

    public static bool IsAdministrator()
    {
        if (IsWindows())
        {
            return new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);
        }
        return false;
    }

    public static bool IsPackagedInstall()
    {
        try
        {
            if (IsWindows() || IsMacOS())
            {
                return false;
            }

            var exePath = GetExePath();
            var baseDir = string.IsNullOrEmpty(exePath) ? StartupPath() : Path.GetDirectoryName(exePath) ?? "";
            var p = baseDir.Replace('\\', '/');

            if (string.IsNullOrEmpty(p))
            {
                return false;
            }

            if (p.StartsWith("/opt/v2rayN", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (p.StartsWith("/usr/lib/v2rayN", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (p.StartsWith("/usr/share/v2rayN", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        catch
        {
        }
        return false;
    }

    private static async Task<string?> GetLinuxUserId()
    {
        var arg = new List<string>() { "-c", "id -u" };
        return await GetCliWrapOutput(Global.LinuxBash, arg);
    }

    public static async Task<string?> SetLinuxChmod(string? fileName)
    {
        if (fileName.IsNullOrEmpty())
        {
            return null;
        }
        if (SetUnixFileMode(fileName))
        {
            Logging.SaveLog($"Successfully set the file execution permission, {fileName}");
            return string.Empty;
        }

        if (fileName.Contains(' '))
        {
            fileName = fileName.AppendQuotes();
        }
        var arg = new List<string>() { "-c", $"chmod +x {fileName}" };
        return await GetCliWrapOutput(Global.LinuxBash, arg);
    }

    public static bool SetUnixFileMode(string? fileName)
    {
        if (IsWindows())
        {
            return false;
        }
        return SetUnixFileModeInternal(fileName);
    }

    [UnsupportedOSPlatform("windows")]
    private static bool SetUnixFileModeInternal(string? fileName)
    {
        try
        {
            if (fileName.IsNullOrEmpty())
            {
                return false;
            }

            if (File.Exists(fileName))
            {
                var currentMode = File.GetUnixFileMode(fileName);
                var executableMode = currentMode | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;
                if (currentMode != executableMode)
                {
                    File.SetUnixFileMode(fileName, executableMode);
                }
                return true;
            }
        }
        catch (Exception ex)
        {
            Logging.SaveLog("SetUnixFileMode", ex);
        }
        return false;
    }

    public static string? GetHomePath()
    {
        return IsWindows()
            ? Environment.ExpandEnvironmentVariables("%HOMEDRIVE%%HOMEPATH%")
            : Environment.GetEnvironmentVariable("HOME");
    }

    #endregion Platform
}
