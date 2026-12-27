namespace ServiceLib.Handler.Fmt;

public class TsubasaFmt : BaseFmt
{
    public const int DefaultPort = 15300;

    public static ProfileItem? Resolve(string str, out string msg)
    {
        msg = ResUI.ConfigurationFormatIncorrect;

        var parsedUrl = Utils.TryUri(str);
        if (parsedUrl == null)
        {
            return null;
        }

        var password = Utils.UrlDecode(parsedUrl.UserInfo);
        if (parsedUrl.IdnHost.IsNullOrEmpty() || password.IsNullOrEmpty())
        {
            return null;
        }

        ProfileItem item = new()
        {
            ConfigType = EConfigType.Tsubasa,
            CoreType = ECoreType.yamabiko,
            Remarks = parsedUrl.GetComponents(UriComponents.Fragment, UriFormat.Unescaped),
            Address = parsedUrl.IdnHost,
            Port = parsedUrl.Port == -1 ? DefaultPort : parsedUrl.Port,
            Password = password,
        };

        var query = Utils.ParseQueryString(parsedUrl.Query);
        var ipRaw = GetQueryValue(query, "ip");
        var look = GetQueryValue(query, "look");
        var sni = GetQueryValue(query, "sni");
        if (sni.IsNullOrEmpty())
        {
            sni = GetQueryValue(query, "look-name");
        }
        var obfs = GetQueryValue(query, "obfs");
        var transport = GetQueryValue(query, "transport");
        var pathsRaw = GetQueryValue(query, "paths");
        var fecRaw = GetQueryValue(query, "fec");
        var via = GetQueryValue(query, "via");
        var also = GetQueryValue(query, "also");

        if (sni.IsNotEmpty())
        {
            item.Sni = Utils.UrlDecode(sni);
        }

        int? paths = int.TryParse(pathsRaw, out var p) && p > 0 ? p : null;
        bool? fec = fecRaw?.Trim().ToLowerInvariant() switch
        {
            "false" or "0" or "off" => false,
            "true" or "1" or "on" => true,
            _ => null,
        };

        var protocolExtra = item.GetProtocolExtra() with
        {
            TsubasaTunAddr = ipRaw.IsNotEmpty() ? Utils.UrlDecode(ipRaw) : null,
            TsubasaLook = look.IsNotEmpty() ? Utils.UrlDecode(look) : null,
            TsubasaObfs = obfs.IsNotEmpty() ? Utils.UrlDecode(obfs) : null,
            TsubasaTransport = transport.IsNotEmpty() ? Utils.UrlDecode(transport) : null,
            TsubasaPaths = paths,
            TsubasaFec = fec,
            TsubasaVia = via.IsNotEmpty() ? Utils.UrlDecode(via) : null,
            TsubasaAlso = also.IsNotEmpty() ? Utils.UrlDecode(also) : null,
        };
        item.SetProtocolExtra(protocolExtra);
        return item;
    }

    public static string? ToUri(ProfileItem? item)
    {
        if (item == null)
        {
            return null;
        }

        var remark = item.Remarks.IsNotEmpty() ? "#" + Utils.UrlEncode(item.Remarks) : string.Empty;
        var extra = item.GetProtocolExtra();
        var dicQuery = new Dictionary<string, string>();

        if (extra.TsubasaTunAddr.IsNotEmpty())
        {
            dicQuery["ip"] = Utils.UrlEncode(extra.TsubasaTunAddr);
        }
        if (extra.TsubasaLook.IsNotEmpty())
        {
            dicQuery["look"] = Utils.UrlEncode(extra.TsubasaLook);
        }
        if (item.Sni.IsNotEmpty())
        {
            dicQuery["sni"] = Utils.UrlEncode(item.Sni);
        }
        if (extra.TsubasaObfs.IsNotEmpty())
        {
            dicQuery["obfs"] = Utils.UrlEncode(extra.TsubasaObfs);
        }
        if (extra.TsubasaTransport.IsNotEmpty())
        {
            dicQuery["transport"] = Utils.UrlEncode(extra.TsubasaTransport);
        }
        if (extra.TsubasaPaths > 0)
        {
            dicQuery["paths"] = extra.TsubasaPaths.Value.ToString();
        }
        if (extra.TsubasaFec == false)
        {
            dicQuery["fec"] = "false";
        }
        if (extra.TsubasaVia.IsNotEmpty())
        {
            dicQuery["via"] = Utils.UrlEncode(extra.TsubasaVia);
        }
        if (extra.TsubasaAlso.IsNotEmpty())
        {
            dicQuery["also"] = Utils.UrlEncode(extra.TsubasaAlso);
        }

        var query = dicQuery.Count > 0
            ? "?" + string.Join("&", dicQuery.Select(x => x.Key + "=" + x.Value))
            : string.Empty;
        var url = $"{Utils.UrlEncode(item.Password)}@{GetIpv6(item.Address)}:{item.Port}";
        return $"{Global.ProtocolShares[EConfigType.Tsubasa]}{url}{query}{remark}";
    }
}
