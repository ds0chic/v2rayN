namespace ServiceLib.Services.CoreConfig;

public class CoreConfigYamabikoService
{
    private readonly CoreConfigContext _context;
    private readonly ProfileItem _node;

    public CoreConfigYamabikoService(CoreConfigContext context)
    {
        _context = context;
        _node = context.Node;
    }

    public RetResult GenerateClientConfigContent()
    {
        var socksPort = _context.InternalSocksPort ?? AppManager.Instance.GetLocalPort(EInboundProtocol.socks);
        return GenerateClientConfigContent(socksPort);
    }

    public RetResult GenerateClientSpeedtestConfig(int socksPort)
    {
        return GenerateClientConfigContent(socksPort);
    }

    public RetResult GenerateClientConfigContent(int socksPort)
    {
        var ret = new RetResult();
        if (_node.Address.IsNullOrEmpty())
        {
            ret.Msg = string.Format(ResUI.MsgInvalidProperty, ResUI.TbAddress);
            return ret;
        }
        if (_node.Port is <= 0 or > 65535)
        {
            ret.Msg = string.Format(ResUI.MsgInvalidProperty, ResUI.TbPort);
            return ret;
        }
        if (_node.Password.IsNullOrEmpty())
        {
            ret.Msg = string.Format(ResUI.MsgInvalidProperty, ResUI.TbId3);
            return ret;
        }

        var extra = _node.GetProtocolExtra();
        var server = FormatHostPort(_node.Address.TrimEx(), _node.Port);
        var tunAddr = ResolveTunAddr(extra.TsubasaTunAddr, _node.IndexId);
        var paths = extra.TsubasaPaths is > 0 and <= 64 ? extra.TsubasaPaths.Value : 4;
        var transport = (extra.TsubasaTransport.NullIfEmpty() ?? "udp").ToLowerInvariant();
        var look = extra.TsubasaLook.NullIfEmpty()?.ToLowerInvariant();
        var obfs = extra.TsubasaObfs.NullIfEmpty()?.ToLowerInvariant();
        var fecEnabled = extra.TsubasaFec ?? true;

        var sb = new StringBuilder();
        // Top-level TOML keys must appear before any [section].
        sb.Append("mode = \"proxy\"\n");
        sb.Append($"socks-listen = \"127.0.0.1:{socksPort}\"\n");
        sb.Append($"password = \"{EscapeToml(_node.Password)}\"\n");
        sb.Append($"server = \"{EscapeToml(server)}\"\n");
        sb.Append($"tun-addr = \"{EscapeToml(tunAddr)}\"\n");
        sb.Append($"paths = {paths}\n");
        sb.Append($"transport = \"{EscapeToml(transport)}\"\n");

        if (look is not null)
        {
            sb.Append($"look = \"{EscapeToml(look)}\"\n");
            if (_node.Sni.IsNotEmpty())
            {
                sb.Append($"look-name = \"{EscapeToml(_node.Sni.TrimEx())}\"\n");
            }
        }

        sb.Append("mtu = 1452\n");
        sb.Append("window = \"auto\"\n");
        sb.Append("policy = \"auto\"\n");
        sb.Append("calibrate = true\n");
        sb.Append("pmtu = true\n");
        sb.Append("reorder = true\n");
        sb.Append("keepalive = \"15s\"\n");

        sb.Append("\n[fec]\n");
        sb.Append($"enabled = {(fecEnabled ? "true" : "false")}\n");

        sb.Append("\n[obfs]\n");
        if (look is not null)
        {
            sb.Append("enabled = false\n");
            sb.Append("prefix = \"none\"\n");
        }
        else if (obfs is not null && obfs != "none")
        {
            sb.Append("enabled = true\n");
            sb.Append($"prefix = \"{EscapeToml(obfs)}\"\n");
        }
        else
        {
            sb.Append("enabled = false\n");
            sb.Append("prefix = \"none\"\n");
        }

        ret.Data = sb.ToString();
        ret.Success = true;
        return ret;
    }

    internal static string ResolveTunAddr(string? rawTunAddr, string? indexId)
    {
        var value = rawTunAddr.TrimEx();
        if (value.IsNullOrEmpty())
        {
            return "10.9.0.2/24";
        }

        var slashIdx = value.IndexOf('/');
        if (slashIdx <= 0)
        {
            return value;
        }

        var ipPart = value[..slashIdx];
        var prefixPart = value[(slashIdx + 1)..];
        if (!IPAddress.TryParse(ipPart, out var ip) || ip.AddressFamily != AddressFamily.InterNetwork)
        {
            return value;
        }

        var bytes = ip.GetAddressBytes();
        if (bytes[3] != 0)
        {
            return value;
        }

        var seed = $"{Environment.MachineName}|{indexId ?? string.Empty}";
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(seed));
        var hostOctet = 2 + (hash[0] % 253); // 2..254 inclusive
        return $"{bytes[0]}.{bytes[1]}.{bytes[2]}.{hostOctet}/{prefixPart}";
    }

    private static string FormatHostPort(string host, int port)
    {
        if (host.Contains(':') && !host.StartsWith('['))
        {
            return $"[{host}]:{port}";
        }
        return $"{host}:{port}";
    }

    private static string EscapeToml(string value)
    {
        return value
            .Replace("\\", "\\\\")
            .Replace("\"", "\\\"")
            .Replace("\r", "\\r")
            .Replace("\n", "\\n")
            .Replace("\t", "\\t");
    }
}
