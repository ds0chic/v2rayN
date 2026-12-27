using ServiceLib.Native;
using ServiceLib.Tests.CoreConfig;
using ServiceLib.ViewModels;

namespace ServiceLib.Tests.Native;

public class V2rayNFastEquivalenceTests
{
    private static bool IsDisabledInEnv()
    {
        var d1 = Environment.GetEnvironmentVariable("FAST_ANYTHING_DISABLE");
        var d2 = Environment.GetEnvironmentVariable("V2RAYN_FAST_DISABLE");
        return string.Equals(d1, "1", StringComparison.OrdinalIgnoreCase)
               || string.Equals(d1, "true", StringComparison.OrdinalIgnoreCase)
               || string.Equals(d2, "1", StringComparison.OrdinalIgnoreCase)
               || string.Equals(d2, "true", StringComparison.OrdinalIgnoreCase);
    }

    private static T RunWithForcedFallback<T>(Func<T> action)
    {
        var prev = V2rayNFastNative.ForceFallbackForTesting.Value;
        V2rayNFastNative.ForceFallbackForTesting.Value = true;
        try
        {
            return action();
        }
        finally
        {
            V2rayNFastNative.ForceFallbackForTesting.Value = prev;
        }
    }

    private static async Task<T> RunWithForcedFallbackAsync<T>(Func<Task<T>> action)
    {
        var prev = V2rayNFastNative.ForceFallbackForTesting.Value;
        V2rayNFastNative.ForceFallbackForTesting.Value = true;
        try
        {
            return await action();
        }
        finally
        {
            V2rayNFastNative.ForceFallbackForTesting.Value = prev;
        }
    }

    [Test]
    public async Task NativeAvailability_ReflectsEnvironmentKillSwitchAndAsyncLocalOverride()
    {
        if (IsDisabledInEnv())
        {
            await V2rayNFastNative.IsNativeLoaded.Should().BeFalse();
            await V2rayNFastNative.IsAvailable.Should().BeFalse();
        }
        else if (RuntimeInformation.ProcessArchitecture is Architecture.X64 or Architecture.Arm64)
        {
            await V2rayNFastNative.IsNativeLoaded.Should().BeTrue();
            await V2rayNFastNative.IsAvailable.Should().BeTrue();

            var availableInFallback = RunWithForcedFallback(() => V2rayNFastNative.IsAvailable);
            await availableInFallback.Should().BeFalse();
            await V2rayNFastNative.IsAvailable.Should().BeTrue();
        }
    }

    [Test]
    public async Task PreprocessSubscription_NativeMatchesFallback_AcrossBomCommentsUrlSafeBase64AndInnerUri()
    {
        var vmessJson = "{\"v\":\"2\",\"ps\":\"VMess-HK\",\"add\":\"hk.example.com\",\"port\":\"443\",\"id\":\"b831381d-6324-4d53-ad4f-8cda48b30811\",\"aid\":\"0\",\"scy\":\"auto\",\"net\":\"ws\",\"type\":\"none\",\"host\":\"hk.example.com\",\"path\":\"/ws\",\"tls\":\"tls\",\"sni\":\"hk.example.com\"}";
        var vmessUri = "vmess://" + Convert.ToBase64String(Encoding.UTF8.GetBytes(vmessJson));

        var masqueNode = new ProfileItem
        {
            IndexId = "masque-orig-1",
            ConfigType = EConfigType.MASQUE,
            CoreType = ECoreType.sing_box,
            Address = "162.159.198.1",
            Port = 443,
            Remarks = "MASQUE-US",
        };
        masqueNode.SetProtocolExtra(new ProtocolExtraItem
        {
            WarpPrivateKey = "privKey123=",
            WarpPublicKey = "pubKey456=",
            WarpAddress = "172.16.0.2/32",
        });

        var xdriveNode = new ProfileItem
        {
            IndexId = "xdrive-orig-1",
            ConfigType = EConfigType.VLESS,
            CoreType = ECoreType.Xray,
            Address = "xd.example.com",
            Port = 443,
            Password = "b831381d-6324-4d53-ad4f-8cda48b30811",
            Network = "xdrive",
            StreamSecurity = Global.StreamSecurity,
            Remarks = "VLESS-XDRIVE-JP",
        };
        xdriveNode.SetTransportExtra(new TransportExtraItem
        {
            XdriveService = "s3",
            XdriveS3Bucket = "bucket-a",
        });

        var innerUris = InnerFmt.ToUri([masqueNode, xdriveNode])!;
        var rawLines = string.Join("\r\n", [
            "\uFEFF# profile-title: base64:dGVzdA==",
            "# subscription-userinfo: upload=1; download=2; total=100",
            vmessUri,
            "vless://b831381d-6324-4d53-ad4f-8cda48b30811@jp.example.com:443?encryption=none&security=reality&sni=www.microsoft.com&fp=chrome&pbk=cHVibGlja2V5MTIzNDU2Nzg5MDEyMzQ1Njc4OTAxMjM&sid=01ab&type=tcp&flow=xtls-rprx-vision#JP-Reality",
            "vless://b831381d-6324-4d53-ad4f-8cda48b30811@jp.example.com:443?encryption=none&security=reality&sni=www.microsoft.com&fp=chrome&pbk=cHVibGlja2V5MTIzNDU2Nzg5MDEyMzQ1Njc4OTAxMjM&sid=01ab&type=tcp&flow=xtls-rprx-vision#JP-Reality",
            "ss://YWVzLTI1Ni1nY206cGFzc3dvcmQxMjM=@sg.example.com:8388#SG-SIP002",
            "trojan://secretpass@de.example.com:443?security=tls&sni=de.example.com&type=grpc&serviceName=grpc1#DE-Trojan",
            "hy2://hypass@us.example.com:8443/?sni=us.example.com&obfs=salamander&obfs-password=salpass#US-Hy2",
            "tuic://b831381d-6324-4d53-ad4f-8cda48b30811:tuicpass@kr.example.com:443?congestion_control=bbr&alpn=h3#KR-TUIC",
            "wireguard://cHJpdmF0ZWtleTEyMzQ1Njc4OTAxMjM0NTY3ODkwMTI=@198.51.100.2:51820?publickey=cHVibGlja2V5MTIzNDU2Nzg5MDEyMzQ1Njc4OTAxMjM=&address=10.0.0.2/32&mtu=1420#WG-TW",
            "anytls://anypass@uk.example.com:443?sni=uk.example.com#GB-AnyTLS",
            "naive+https://user1:pass1@fr.example.com:443#FR-Naive",
            "socks5://suser:spass@ca.example.com:1080#CA-Socks5",
            innerUris.Trim()
        ]);

        // Encode as URL-safe unpadded Base64 with tab & CRLF wrapping and leading UTF-8 BOM
        var stdB64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(rawLines))
            .Replace('+', '-')
            .Replace('/', '_')
            .TrimEnd('=');
        var wrappedB64 = "\uFEFF  " + stdB64[..60] + "\r\n\t" + stdB64[60..] + "\r\n";

        var nativePrep = ConfigDbHandler.PreprocessSubscription(wrappedB64, dedupLines: true);
        var fallbackPrep = RunWithForcedFallback(() => ConfigDbHandler.PreprocessSubscription(wrappedB64, dedupLines: true));

        await nativePrep.HasInnerUri.Should().BeTrue();
        await nativePrep.HasInnerUri.Should().BeEqualTo(fallbackPrep.HasInnerUri);
        await nativePrep.ShareSchemeCount.Should().BeEqualTo(10);
        await nativePrep.ShareSchemeCount.Should().BeEqualTo(fallbackPrep.ShareSchemeCount);
        await nativePrep.Lines.Length.Should().BeEqualTo(fallbackPrep.Lines.Length);
        for (var i = 0; i < nativePrep.Lines.Length; i++)
        {
            await nativePrep.Lines[i].Should().BeEqualTo(fallbackPrep.Lines[i]);
        }

        // End-to-end AddBatchServers equivalence (including MASQUE + XDRIVE inner URIs)
        var config = CoreConfigTestFactory.CreateConfig();
        CoreConfigTestFactory.BindAppManagerConfig(config);
        SQLiteHelper.Instance.CreateTable<SubItem>();
        SQLiteHelper.Instance.CreateTable<ProfileItem>();
        SQLiteHelper.Instance.CreateTable<ProfileExItem>();

        var subNative = $"sub-nat-{Guid.NewGuid():N}";
        var subFallback = $"sub-fb-{Guid.NewGuid():N}";

        var countNative = await ConfigDbHandler.AddBatchServers(wrappedB64, subNative, isSub: true);
        var countFallback = await RunWithForcedFallbackAsync(() => ConfigDbHandler.AddBatchServers(wrappedB64, subFallback, isSub: true));

        await countNative.Should().BeEqualTo(12);
        await countNative.Should().BeEqualTo(countFallback);

        var itemsNative = (await ConfigDbQuery.ProfileItems(subNative)).OrderBy(x => x.Remarks).ToList();
        var itemsFallback = (await ConfigDbQuery.ProfileItems(subFallback)).OrderBy(x => x.Remarks).ToList();
        await itemsNative.Count.Should().BeEqualTo(itemsFallback.Count);

        await itemsNative.Any(x => x.ConfigType == EConfigType.MASQUE && x.Remarks == "MASQUE-US").Should().BeTrue();
        await itemsNative.Any(x => x.Network == "xdrive" && x.Remarks == "VLESS-XDRIVE-JP").Should().BeTrue();

        for (var i = 0; i < itemsNative.Count; i++)
        {
            var a = itemsNative[i];
            var b = itemsFallback[i];
            await a.ConfigType.Should().BeEqualTo(b.ConfigType);
            await a.Remarks.Should().BeEqualTo(b.Remarks);
            await a.Address.Should().BeEqualTo(b.Address);
            await a.Port.Should().BeEqualTo(b.Port);
            await a.Password.Should().BeEqualTo(b.Password);
            await a.Username.Should().BeEqualTo(b.Username);
            await a.Network.Should().BeEqualTo(b.Network);
            await a.StreamSecurity.Should().BeEqualTo(b.StreamSecurity);
            await a.Sni.Should().BeEqualTo(b.Sni);
            await a.PublicKey.Should().BeEqualTo(b.PublicKey);
            await a.ShortId.Should().BeEqualTo(b.ShortId);
            await a.ProtoExtra.Should().BeEqualTo(b.ProtoExtra);
            await a.TransportExtra.Should().BeEqualTo(b.TransportExtra);
        }
    }

    [Test]
    [NotInParallel]
    public async Task ClashYamlPatcher_HandlesBomCol0SeqSecretsAndFallbacks_MatchingYamlDotNet()
    {
        try
        {
            var cases = new (string Name, string Yaml, bool AllowLan, bool EnableTun, string? ExpectedUserSecret)[]
            {
                (
                    "BOM + Go col-0 sequences + URL & + rule * + no trailing newline + empty double-quoted secret",
                    "\uFEFFmixed-port: 7890\nsecret: \"\"\nproxies:\n- name: hk-ws\n  type: vless\n  server: hk.example.com\n  port: 443\n  ws-opts:\n    path: /ws?ed=2048&token=abc\nrules:\n- DOMAIN-SUFFIX,*.google.com,PROXY\n- MATCH,DIRECT",
                    true,
                    false,
                    null
                ),
                (
                    "Unquoted tilde null secret + TUN injection",
                    "port: 7890\nsecret: ~\nproxies:\n  - { name: p1, type: ss, server: 1.1.1.1, port: 8388, cipher: aes-128-gcm, password: !<str> 123456 }\nrules:\n  - MATCH,DIRECT\n",
                    false,
                    true,
                    null
                ),
                (
                    "Unquoted NULL keyword secret",
                    "mixed-port: 7890\nsecret: NULL\nproxies: []\n",
                    false,
                    false,
                    null
                ),
                (
                    "Quoted 'null' literal user secret is preserved",
                    "mixed-port: 7890\nsecret: \"null\"\nproxies: []\n",
                    false,
                    false,
                    "null"
                ),
                (
                    "User secret containing hash and colon inside quotes",
                    "mixed-port: 7890\nsecret: \"sec:123 # keep-me\"\nproxies: []\n",
                    true,
                    false,
                    "sec:123 # keep-me"
                ),
                (
                    "Fallback (-2) on YAML anchors and merge keys",
                    "proxy-base: &base\n  type: ss\n  server: 1.2.3.4\n  port: 443\nproxies:\n  - name: node1\n    <<: *base\n",
                    false,
                    false,
                    null
                ),
                (
                    "Fallback (-2) on document markers and escaped quote secret",
                    "---\nmixed-port: 7890\nsecret: \"a\\\"b\"\nproxies: []\n...\n",
                    false,
                    false,
                    "a\"b"
                ),
            };

            foreach (var tc in cases)
            {
                var (nativeYaml, nativeSecret) = await RunClashConfigAsync(tc.Yaml, tc.AllowLan, tc.EnableTun, forceFallback: false);
                var (fallbackYaml, fallbackSecret) = await RunClashConfigAsync(tc.Yaml, tc.AllowLan, tc.EnableTun, forceFallback: true);

                var expectedSecret = tc.ExpectedUserSecret ?? ClashApiSecret.Generated;
                await nativeSecret.Should().BeEqualTo(expectedSecret).Because(tc.Name);
                await fallbackSecret.Should().BeEqualTo(expectedSecret).Because(tc.Name);

                var domNative = YamlUtils.FromYaml(nativeYaml);
                var domFallback = YamlUtils.FromYaml(fallbackYaml);
                await domNative.Should().NotBeNull().Because(tc.Name);
                await domFallback.Should().NotBeNull().Because(tc.Name);

                foreach (var key in new[] { "mixed-port", "log-level", "external-controller", "secret", "allow-lan", "ipv6", "mode" })
                {
                    var kNode = new YamlDotNet.RepresentationModel.YamlScalarNode(key);
                    var vNat = ((YamlDotNet.RepresentationModel.YamlScalarNode)domNative!.Children[kNode]).Value;
                    var vFb = ((YamlDotNet.RepresentationModel.YamlScalarNode)domFallback!.Children[kNode]).Value;
                    await vNat.Should().BeEqualTo(vFb).Because($"{tc.Name} -> key '{key}'");
                }

                if (tc.AllowLan)
                {
                    var bKey = new YamlDotNet.RepresentationModel.YamlScalarNode("bind-address");
                    var bNat = ((YamlDotNet.RepresentationModel.YamlScalarNode)domNative!.Children[bKey]).Value;
                    await bNat.Should().BeEqualTo("*").Because(tc.Name);
                }

                if (tc.EnableTun)
                {
                    var tKey = new YamlDotNet.RepresentationModel.YamlScalarNode("tun");
                    await domNative!.Children.ContainsKey(tKey).Should().BeTrue().Because(tc.Name);
                }
            }
        }
        finally
        {
            ClashApiSecret.Apply();
        }

        static async Task<(string OutputYaml, string ActiveSecret)> RunClashConfigAsync(
            string inputYaml,
            bool allowLan,
            bool enableTun,
            bool forceFallback)
        {
            ClashApiSecret.Apply();
            var config = CoreConfigTestFactory.CreateConfig(ECoreType.mihomo);
            config.Inbound.First().AllowLANConn = allowLan;
            CoreConfigTestFactory.BindAppManagerConfig(config);

            var src = Path.GetTempFileName();
            var dst = Path.GetTempFileName();
            try
            {
                await File.WriteAllTextAsync(src, inputYaml);
                var node = new ProfileItem
                {
                    Address = src,
                    ConfigType = EConfigType.Custom,
                    Remarks = "clash-eq",
                };
                var svc = new CoreConfigClashService(config, enableTun);
                var ret = forceFallback
                    ? await RunWithForcedFallbackAsync(() => svc.GenerateClientCustomConfig(node, dst))
                    : await svc.GenerateClientCustomConfig(node, dst);
                await ret.Success.Should().BeTrue().Because(ret.Msg);
                return (await File.ReadAllTextAsync(dst), ClashApiSecret.Active);
            }
            finally
            {
                File.Delete(src);
                File.Delete(dst);
            }
        }
    }

    [Test]
    public async Task DynamicRegionClassifierAndLineFilter_MatchManagedRegexSemantics_IncludingMultiThreadAndFallbacks()
    {
        var config = CoreConfigTestFactory.CreateConfig();
        CoreConfigTestFactory.BindAppManagerConfig(config);
        SQLiteHelper.Instance.CreateTable<SubItem>();
        SQLiteHelper.Instance.CreateTable<ProfileItem>();
        SQLiteHelper.Instance.CreateTable<ProfileExItem>();

        var sampleRemarks = new[]
        {
            "🇯🇵 JP Tokyo 01",
            "🇺🇸 United States LAX",
            "🇭🇰 Hong Kong IPLC 0.5x",
            "🇹🇼 台灣 Hinet",
            "🇸🇬 Singapore BGP",
            "🇩🇪 Germany Frankfurt",
            "🇬🇧 Britain London",
            "🇭🇰 HK 剩余流量: 88.5 GB",
            "🇺🇸 US Reset in 5 days",
            "　\t  ",
            "Unknown Mars Node",
        };

        async Task<List<string>> CreateSubAndGroupAsync(bool fallback)
        {
            var subId = $"sub-reg-{Guid.NewGuid():N}";
            var sub = new SubItem { Id = subId, Remarks = "RegSub" };
            await SQLiteHelper.Instance.ReplaceAsync(sub);

            var rows = new List<ProfileItem>();
            // > 1200 nodes to exercise multi-threaded worker scaling (count / 512 >= 2)
            for (var i = 0; i < 1250; i++)
            {
                rows.Add(new ProfileItem
                {
                    IndexId = $"n-{subId}-{i}",
                    Subid = subId,
                    ConfigType = EConfigType.Trojan,
                    Address = "example.com",
                    Port = 443,
                    Password = "pw",
                    Remarks = sampleRemarks[i % sampleRemarks.Length],
                });
            }
            await SQLiteHelper.Instance.InsertAllAsync(rows);

            var ret = fallback
                ? await RunWithForcedFallbackAsync(() => ConfigDbHandler.AddGroupRegionServer(sub))
                : await ConfigDbHandler.AddGroupRegionServer(sub);
            await ret.Success.Should().BeTrue();

            var all = await ConfigDbQuery.ProfileItems(subId);
            return all
                .Where(p => p.ConfigType == EConfigType.PolicyGroup)
                .Select(p => $"{p.Remarks}|{p.GetProtocolExtra().Filter}")
                .OrderBy(s => s, StringComparer.Ordinal)
                .ToList();
        }

        var nativeGroups = await CreateSubAndGroupAsync(fallback: false);
        var fallbackGroups = await CreateSubAndGroupAsync(fallback: true);

        await nativeGroups.Count.Should().BeEqualTo(7); // JP, US, HK, TW, SG, DE, GB
        await nativeGroups.Count.Should().BeEqualTo(fallbackGroups.Count);
        for (var i = 0; i < nativeGroups.Count; i++)
        {
            await nativeGroups[i].Should().BeEqualTo(fallbackGroups[i]);
        }

        // Batch filter lines: Unicode whitespace, normal DFA regex, and .NET-specific fallback (-2)
        var testLines = new[]
        {
            "",
            "   ",
            "\u3000", // Ideographic space (Extension.IsNullOrEmpty == true)
            "[Warning] connection reset by peer",
            "[Debug] keepalive tick",
            "trailing-newline\n",
            "dup-dup",
        };

        var patterns = new[]
        {
            "",
            "   ",
            @"\[Warning\]|reset",
            @"^(?!.*\[Debug\]).*$",      // negative lookahead -> -2 fallback
            @"(dup)-\1",                 // backreference -> -2 fallback
            @"^[a-z-[d-f]]+$",           // character-class subtraction -> -2 fallback
            @"^trailing-newline$",       // `$` with `\n` in input -> -2 fallback
            @"([unclosed-invalid",       // invalid regex -> fail-open true
        };

        foreach (var pat in patterns)
        {
            var expected = testLines.Select(line => Utils.IsRegexMatch(line, pat)).ToArray();
            bool[] actual;
            if (V2rayNFastNative.TryFilterLinesBatch(pat, testLines, out var fastMatches))
            {
                actual = fastMatches;
            }
            else
            {
                actual = testLines.Select(line => Utils.IsRegexMatch(line, pat)).ToArray();
            }

            await actual.Length.Should().BeEqualTo(expected.Length);
            for (var i = 0; i < expected.Length; i++)
            {
                await actual[i].Should().BeEqualTo(expected[i]).Because($"pattern='{pat}', line[{i}]='{testLines[i]}'");
            }
        }
    }

    [Test]
    public async Task Rule4SboxClone_PreservesAll55Properties_AndIsolatesAllListsAndNestedRules()
    {
        var original = new Rule4Sbox
        {
            outbound = "proxy",
            server = "dns-remote",
            disable_cache = true,
            type = "logical",
            mode = "and",
            ip_is_private = false,
            client_subnet = "1.2.3.0/24",
            rewrite_ttl = 60,
            invert = true,
            clash_mode = "Rule",
            inbound = ["mixed-in"],
            protocol = ["tls", "quic"],
            network = ["tcp", "udp"],
            port = [80, 443],
            port_range = ["1000:2000"],
            geosite = ["cn"],
            domain = ["example.com"],
            domain_suffix = [".example.org"],
            domain_keyword = ["google"],
            domain_regex = ["^.*\\.test$"],
            geoip = ["private"],
            ip_cidr = ["10.0.0.0/8"],
            source_ip_cidr = ["192.168.0.0/16"],
            process_name = ["chrome.exe"],
            process_path = ["C:\\Program Files\\App\\app.exe"],
            rule_set = ["geosite-cn"],
            rules =
            [
                new Rule4Sbox
                {
                    domain = ["nested.example.com"],
                    port = [8443],
                    invert = false,
                }
            ],
            action = "route",
            strategy = "prefer_ipv4",
            sniffer = ["http", "tls"],
            rcode = "NOERROR",
            query_type = [1, 28],
            answer = ["*. IN A 127.0.0.1"],
            ns = ["ns1.example.com"],
            extra = ["extra1"],
            method = "drop",
            no_drop = false,
            source_ip_is_private = true,
            ip_accept_any = true,
            source_port = 5353,
            source_port_range = ["3000:4000"],
            network_type = ["wifi"],
            network_is_expensive = false,
            network_is_constrained = true,
            wifi_ssid = ["CorpWiFi"],
            wifi_bssid = ["00:11:22:33:44:55"],
            rule_set_ip_cidr_match_source = true,
            rule_set_ip_cidr_accept_empty = false,
            tls_fragment = new() { segment = true, record = true },
            preferred_by = ["hosts-dns"],
            match_response = "eval-1",
            tag = "rule-tag-1",
            race = true,
            speculative = true,
        };

        var expectedJson = JsonUtils.Serialize(original, indented: false, nullValue: true);
        var cloned = original.Clone();
        var clonedJson = JsonUtils.Serialize(cloned, indented: false, nullValue: true);

        await clonedJson.Should().BeEqualTo(expectedJson);

        // Mutate every list and nested rule on `cloned` and verify `original` is 100% untouched
        cloned.inbound!.Add("mut");
        cloned.protocol!.Clear();
        cloned.network!.Add("icmp");
        cloned.port!.Add(8080);
        cloned.port_range!.Clear();
        cloned.geosite!.Add("geolocation-!cn");
        cloned.domain!.Add("mut.com");
        cloned.domain_suffix!.Clear();
        cloned.domain_keyword!.Clear();
        cloned.domain_regex!.Clear();
        cloned.geoip!.Clear();
        cloned.ip_cidr!.Clear();
        cloned.source_ip_cidr!.Clear();
        cloned.process_name!.Clear();
        cloned.process_path!.Clear();
        cloned.rule_set!.Clear();
        cloned.sniffer!.Clear();
        cloned.query_type!.Clear();
        cloned.answer!.Clear();
        cloned.ns!.Clear();
        cloned.extra!.Clear();
        cloned.source_port_range!.Clear();
        cloned.network_type!.Clear();
        cloned.wifi_ssid!.Clear();
        cloned.wifi_bssid!.Clear();
        cloned.rules![0].domain!.Add("mut-nested.com");
        cloned.rules.Add(new Rule4Sbox { action = "reject" });

        var afterMutationOriginalJson = JsonUtils.Serialize(original, indented: false, nullValue: true);
        await afterMutationOriginalJson.Should().BeEqualTo(expectedJson);
    }

    [Test]
    public async Task V2rayRouting_TrailingCommentedDomain_DoesNotThrowOrDropRule()
    {
        var config = CoreConfigTestFactory.CreateConfig(ECoreType.Xray);
        var node = CoreConfigTestFactory.CreateVmessNode(ECoreType.Xray, "v2-node", "v2-node");
        var rules = new List<RulesItem>
        {
            new()
            {
                Id = "r1",
                Enabled = true,
                OutboundTag = Global.DirectTag,
                Domain = ["domain:baidu.com", "full:qq<COMMA>test.com", "#trailing-comment"],
                Ip = ["10.0.0.0/8"],
            },
        };
        var ctx = new CoreConfigContext
        {
            Node = node,
            RunCoreType = ECoreType.Xray,
            AppConfig = config,
            RoutingItem = new RoutingItem
            {
                Id = "rt1",
                DomainStrategy = Global.AsIs,
                RuleSet = JsonUtils.Serialize(rules, false),
            },
        };

        var ret = new CoreConfigV2rayService(ctx).GenerateClientConfigContent();
        await ret.Success.Should().BeTrue().Because(ret.Msg);

        var parsed = JsonUtils.Deserialize<V2rayConfig>(ret.Data?.ToString());
        await parsed.Should().NotBeNull();
        var domainRule = parsed!.routing.rules.FirstOrDefault(r => r.domain?.Contains("domain:baidu.com") == true);
        await domainRule.Should().NotBeNull();
        await domainRule!.domain!.Count.Should().BeEqualTo(2);
        await domainRule.domain[1].Should().BeEqualTo("full:qq,test.com");
    }

    [Test]
    public async Task GroupBHelpers_Base64QueryHostsIpAndClashConnections_PreserveEdgeCaseSemantics()
    {
        // Base64 IsBase64String & Base64Decode (tabs, URL-safe, unpadded)
        await Utils.IsBase64String("").Should().BeFalse();
        await Utils.IsBase64String("   ").Should().BeFalse();
        await Utils.IsBase64String("YWJjZA==").Should().BeTrue();
        await Utils.IsBase64String("YWJjZA").Should().BeFalse();

        var expectedDecoded = "vless://u@a.com:343?path=/a+b/c_d";
        var rawUrlSafe = Convert.ToBase64String(Encoding.UTF8.GetBytes(expectedDecoded))
            .Replace('+', '-')
            .Replace('/', '_')
            .TrimEnd('=');
        var urlSafeTabbed = $" \t{rawUrlSafe[..12]}\r\n\t{rawUrlSafe[12..]} \n";
        await Utils.Base64Decode(urlSafeTabbed).Should().BeEqualTo(expectedDecoded);

        // ParseQueryString edge cases ("", "?", "=val", "k=a=b&k=second&enc=%2F%3F")
        await Utils.ParseQueryString("").Count.Should().BeEqualTo(0);
        await Utils.ParseQueryString("?").Count.Should().BeEqualTo(0);
        var qs = Utils.ParseQueryString("?=emptykey&k=a=b&k=ignored&enc=%2F%3F&noeq");
        await qs[""].Should().BeEqualTo("emptykey");
        await qs["k"].Should().BeEqualTo("a=b");
        await qs["enc"].Should().BeEqualTo("/?");

        // ParseHostsToDictionary
        var hosts = Utils.ParseHostsToDictionary("# full comment\r\n  127.0.0.1\tlocalhost  local.dev \n127.0.0.1 extra.local\nsingle_token_ignored\n");
        await hosts.Count.Should().BeEqualTo(1);
        await hosts["127.0.0.1"].Count.Should().BeEqualTo(3);
        await hosts["127.0.0.1"][2].Should().BeEqualTo("extra.local");

        // IsIpAddress & IsPrivateNetwork
        await Utils.IsIpAddress(" 192.168.1.1 ").Should().BeTrue();
        await Utils.IsIpAddress("127.1").Should().BeFalse(); // must have 3 dots
        await Utils.IsIpAddress("2001:db8::1").Should().BeTrue();
        await Utils.IsPrivateNetwork("172.31.255.1").Should().BeTrue();
        await Utils.IsPrivateNetwork("172.32.0.1").Should().BeFalse();
        await Utils.IsPrivateNetwork("::ffff:10.1.2.3").Should().BeTrue();
        await Utils.IsPrivateNetwork("::ffff:8.8.8.8").Should().BeFalse();

        // ClashConnectionsViewModel: dest == null with sniffHost != null must NOT append " (sniffHost)"
        var vm = new ClashConnectionsViewModel();
        var now = DateTime.Now;
        var conns = new List<ConnectionItem>
        {
            new()
            {
                id = "c1",
                start = now,
                rule = "MATCH",
                chains = ["PROXY"],
                metadata = new MetadataItem
                {
                    host = "",
                    destinationIP = null!,
                    destinationPort = "443",
                    sniffHost = "sniffed.example.com",
                },
            },
            new()
            {
                id = "c2",
                start = now,
                rule = "DOMAIN",
                chains = ["DIRECT"],
                metadata = new MetadataItem
                {
                    host = "api.github.com",
                    destinationIP = "140.82.113.6",
                    destinationPort = "443",
                    sniffHost = "other.github.com",
                },
            },
        };

        await vm.RefreshConnections(conns);
        await vm.ConnectionItems.Count.Should().BeEqualTo(2);
        await vm.ConnectionItems[0].Host.Should().BeEqualTo(":443");
        await vm.ConnectionItems[1].Host.Should().BeEqualTo("api.github.com:443 (other.github.com)");

        vm.HostFilter = "other.github";
        await vm.RefreshConnections(conns);
        await vm.ConnectionItems.Count.Should().BeEqualTo(1);
        await vm.ConnectionItems[0].Id.Should().BeEqualTo("c2");

        vm.HostFilter = "api.github.com:443";
        await vm.RefreshConnections(conns);
        await vm.ConnectionItems.Count.Should().BeEqualTo(1);
        await vm.ConnectionItems[0].Id.Should().BeEqualTo("c2");
    }
}
