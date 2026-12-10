namespace ServiceLib.Services.CoreConfig;

public partial class CoreConfigV2rayService
{
    private void GenRouting()
    {
        try
        {
            if (context.IsTunEnabled)
            {
                var tunRules = JsonUtils.Deserialize<List<RulesItem4Ray>>(EmbedUtils.GetEmbedText(Global.V2raySampleTunRules));
                if (tunRules != null)
                {
                    _coreConfig.routing.rules.AddRange(tunRules);
                }
                var lstDirectExe = BuildRoutingDirectExe();
                if (lstDirectExe.Count > 0)
                {
                    _coreConfig.routing.rules.Add(new()
                    {
                        port = "53",
                        process = lstDirectExe,
                        outboundTag = Global.DnsOutboundTag,
                    });
                    _coreConfig.routing.rules.Add(new()
                    {
                        process = lstDirectExe,
                        outboundTag = Global.DirectTag,
                    });
                }
                _coreConfig.routing.rules.Add(new()
                {
                    inboundTag = ["tun"],
                    port = "53",
                    outboundTag = Global.DnsOutboundTag,
                });
            }
            if (_coreConfig.routing?.rules != null)
            {
                _coreConfig.routing.domainStrategy = _config.RoutingBasicItem.DomainStrategy;

                var routing = context.RoutingItem;
                if (routing != null)
                {
                    if (routing.DomainStrategy.IsNotEmpty())
                    {
                        _coreConfig.routing.domainStrategy = routing.DomainStrategy;
                    }
                    var rules = JsonUtils.Deserialize<List<RulesItem>>(routing.RuleSet) ?? [];
                    foreach (var item in rules)
                    {
                        if (!item.Enabled)
                        {
                            continue;
                        }

                        if (item.RuleType == ERuleType.DNS)
                        {
                            continue;
                        }

                        GenRoutingUserRule(item);
                    }
                }
                var balancerTagList = _coreConfig.routing.balancers
                    ?.Select(p => p.tag)
                    .ToHashSet() ?? [];
                if (balancerTagList.Count > 0)
                {
                    foreach (var rulesItem in _coreConfig.routing.rules.Where(r => balancerTagList.Contains(r.outboundTag + Global.BalancerTagSuffix)))
                    {
                        rulesItem.balancerTag = rulesItem.outboundTag + Global.BalancerTagSuffix;
                        rulesItem.outboundTag = null;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Logging.SaveLog(_tag, ex);
        }
    }

    private void GenRoutingUserRule(RulesItem? item)
    {
        try
        {
            if (item == null)
            {
                return;
            }
            var outboundTag = GenRoutingUserRuleOutbound(item.OutboundTag ?? Global.ProxyTag);
            var port = item.Port.IsNullOrEmpty() ? null : item.Port;
            var network = item.Network.IsNullOrEmpty() ? null : item.Network;
            var protocol = item.Protocol is { Count: > 0 } ? item.Protocol : null;
            var inboundTag = item.InboundTag is { Count: > 0 } ? item.InboundTag : null;

            RulesItem4Ray CreateBaseRule() => new()
            {
                type = "field",
                outboundTag = outboundTag,
                port = port,
                network = network,
                protocol = protocol is not null ? [.. protocol] : null,
                inboundTag = inboundTag is not null ? [.. inboundTag] : null,
            };

            var hasDomainIp = false;
            if (item.Domain is { Count: > 0 })
            {
                var domains = new List<string>(item.Domain.Count);
                foreach (var d in item.Domain)
                {
                    if (d.StartsWith('#'))
                    {
                        continue;
                    }
                    domains.Add(d.Contains(Global.RoutingRuleComma, StringComparison.Ordinal)
                        ? d.Replace(Global.RoutingRuleComma, ",")
                        : d);
                }
                if (domains.Count > 0)
                {
                    var it = CreateBaseRule();
                    it.domain = domains;
                    _coreConfig.routing.rules.Add(it);
                }
                hasDomainIp = true;
            }
            if (item.Ip is { Count: > 0 })
            {
                var it = CreateBaseRule();
                it.ip = [.. item.Ip];
                _coreConfig.routing.rules.Add(it);
                hasDomainIp = true;
            }
            if (item.Process is { Count: > 0 })
            {
                var it = CreateBaseRule();
                it.process = [.. item.Process];
                _coreConfig.routing.rules.Add(it);
                hasDomainIp = true;
            }
            if (!hasDomainIp)
            {
                if (port.IsNotEmpty()
                    || protocol is { Count: > 0 }
                    || inboundTag is { Count: > 0 }
                    || network != null)
                {
                    _coreConfig.routing.rules.Add(CreateBaseRule());
                }
            }
        }
        catch (Exception ex)
        {
            Logging.SaveLog(_tag, ex);
        }
    }

    private string GenRoutingUserRuleOutbound(string outboundTag)
    {
        if (Global.OutboundTags.Contains(outboundTag))
        {
            return outboundTag;
        }

        var node = context.AllProxiesMap.GetValueOrDefault($"remark:{outboundTag}");

        if (node == null
            || (!Global.XraySupportConfigType.Contains(node.ConfigType)
            && !node.ConfigType.IsGroupType()
            && node.ConfigType is not EConfigType.Outbound))
        {
            return Global.ProxyTag;
        }

        var tag = $"{node.IndexId}-{Global.ProxyTag}-{node.Remarks}";
        if (_coreConfig.outbounds.Any(p => p.tag.StartsWith(tag)))
        {
            return tag;
        }

        var service = new CoreConfigV2rayService(context with { Node = node, });
        var proxyOutbounds = service.BuildAllProxyOutbounds(tag);
        _coreConfig.outbounds.AddRange(proxyOutbounds);
        if (proxyOutbounds.Count(n => n.tag.StartsWith(tag)) > 1)
        {
            var multipleLoad = service.FindFirstPolicyGroupMultipleLoad() ?? EMultipleLoad.LeastPing;
            GenObservatory(multipleLoad, tag);
            GenBalancer(multipleLoad, tag);
        }

        return tag;
    }

    private RulesItem4Ray BuildFinalRule(bool useRoutingFinal = true)
    {
        var finalOutboundTag = useRoutingFinal
            ? RoutingRuleUtils.GetFinalOutboundTag(context.RoutingItem)
            : Global.ProxyTag;
        var outboundTag = finalOutboundTag == Global.BlockTag
            ? Global.BlockTag
            : GenRoutingUserRuleOutbound(finalOutboundTag);

        var finalRule = new RulesItem4Ray()
        {
            type = "field",
            network = "tcp,udp",
            outboundTag = outboundTag,
        };
        var balancer =
            _coreConfig?.routing?.balancers?.FirstOrDefault(b => b.tag == outboundTag + Global.BalancerTagSuffix, null);
        var domainStrategy = _coreConfig.routing?.domainStrategy ?? Global.AsIs;
        if (balancer is not null)
        {
            finalRule.outboundTag = null;
            finalRule.balancerTag = balancer.tag;
        }
        if (domainStrategy == Global.IPIfNonMatch)
        {
            finalRule.network = null;
            finalRule.ip = ["0.0.0.0/0", "::/0"];
        }
        return finalRule;
    }

    private List<string> BuildRoutingDirectExe()
    {
        var directExeSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var allCoreInfo = CoreInfoManager.Instance.GetCoreInfo();

        foreach (var coreConfig in allCoreInfo)
        {
            if (!context.ProtectCoreTypeList.Contains(coreConfig.CoreType))
            {
                continue;
            }
            if (coreConfig.CoreType == ECoreType.v2rayN)
            {
                continue;
            }
            if (coreConfig.CoreExes == null)
            {
                continue;
            }
            if (coreConfig.CoreType == ECoreType.Xray)
            {
                directExeSet.Add("xray/");
                continue;
            }
            foreach (var baseExeName in coreConfig.CoreExes)
            {
                var exePath = CoreInfoManager.Instance.GetCoreExecFile(coreConfig, out _);
                if (!exePath.IsNullOrEmpty())
                {
                    directExeSet.Add(exePath);
                }
            }
        }
        directExeSet.Add("self/");

        return directExeSet.ToList();
    }
}
