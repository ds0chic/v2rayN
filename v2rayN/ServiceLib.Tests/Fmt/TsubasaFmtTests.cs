using System.Reflection;
using System.Text.RegularExpressions;
using ServiceLib.Enums;
using ServiceLib.Handler.Builder;
using ServiceLib.Handler.Fmt;
using ServiceLib.Manager;
using ServiceLib.Models.CoreConfigs;
using ServiceLib.Models.Entities;
using ServiceLib.Services.CoreConfig;
using ServiceLib.Tests.CoreConfig;

namespace ServiceLib.Tests.Fmt;

[NotInParallel]
public class TsubasaFmtTests
{
    [Test]
    public async Task ResolveConfig_QuicAndObfsLinks_ParseAllFields()
    {
        const string quicUri = "tsubasa://b1iBEkf4VvguzfSDSb1giCUI5DwYAOUk@61.124.62.182:15300?ip=10.9.0.0%2F24&look=quic&sni=www.cloudflare.com#Tokyo-61";
        var quic = FmtHandler.ResolveConfig(quicUri, out _);
        await quic.Should().NotBeNull();
        await quic!.ConfigType.Should().BeEqualTo(EConfigType.Tsubasa);
        await quic.CoreType.Should().BeEqualTo(ECoreType.yamabiko);
        await quic.Address.Should().BeEqualTo("61.124.62.182");
        await quic.Port.Should().BeEqualTo(15300);
        await quic.Password.Should().BeEqualTo("b1iBEkf4VvguzfSDSb1giCUI5DwYAOUk");
        await quic.Sni.Should().BeEqualTo("www.cloudflare.com");
        await quic.Remarks.Should().BeEqualTo("Tokyo-61");
        var qExtra = quic.GetProtocolExtra();
        await qExtra.TsubasaTunAddr.Should().BeEqualTo("10.9.0.0/24");
        await qExtra.TsubasaLook.Should().BeEqualTo("quic");
        await qExtra.TsubasaObfs.Should().BeNull();

        const string obfsUri = "tsubasa://secret@example.com?ip=10.9.0.5%2F24&obfs=tls&transport=faketcp&paths=6&fec=false&via=v1&also=a1#Tokyo-TLS";
        var obfs = FmtHandler.ResolveConfig(obfsUri, out _);
        await obfs.Should().NotBeNull();
        await obfs!.Port.Should().BeEqualTo(TsubasaFmt.DefaultPort);
        await obfs.Remarks.Should().BeEqualTo("Tokyo-TLS");
        var oExtra = obfs.GetProtocolExtra();
        await oExtra.TsubasaTunAddr.Should().BeEqualTo("10.9.0.5/24");
        await oExtra.TsubasaObfs.Should().BeEqualTo("tls");
        await oExtra.TsubasaTransport.Should().BeEqualTo("faketcp");
        await oExtra.TsubasaPaths.Should().BeEqualTo(6);
        await oExtra.TsubasaFec.Should().BeFalse();
        await oExtra.TsubasaVia.Should().BeEqualTo("v1");
        await oExtra.TsubasaAlso.Should().BeEqualTo("a1");
    }

    [Test]
    public async Task ToUri_RoundTrip_SpecialCharsDefaultPortIpv6AndAllKeys()
    {
        var item = new ProfileItem
        {
            ConfigType = EConfigType.Tsubasa,
            CoreType = ECoreType.yamabiko,
            Address = "2001:db8::1",
            Port = TsubasaFmt.DefaultPort,
            Password = "p@ss:w/rd+1=2",
            Sni = "www.cloudflare.com",
            Remarks = "东京 QUIC/1",
        };
        item.SetProtocolExtra(new ProtocolExtraItem
        {
            TsubasaTunAddr = "10.9.0.0/24",
            TsubasaLook = "quic",
            TsubasaObfs = "tls",
            TsubasaTransport = "faketcp-auto",
            TsubasaPaths = 8,
            TsubasaFec = false,
            TsubasaVia = "relay-1",
            TsubasaAlso = "backup-2",
        });

        var uri = FmtHandler.GetShareUri(item);
        await uri.Should().NotBeNull();
        await uri!.Should().StartWith("tsubasa://");
        await uri.Should().Contain("[2001:db8::1]:15300");
        await uri.Should().Contain("ip=10.9.0.0%2F24");
        await uri.Should().Contain("fec=false");

        var parsed = FmtHandler.ResolveConfig(uri, out _);
        await parsed.Should().NotBeNull();
        await parsed!.Address.Should().BeEqualTo("2001:db8::1");
        await parsed.Port.Should().BeEqualTo(15300);
        await parsed.Password.Should().BeEqualTo("p@ss:w/rd+1=2");
        await parsed.Sni.Should().BeEqualTo("www.cloudflare.com");
        await parsed.Remarks.Should().BeEqualTo("东京 QUIC/1");
        var extra = parsed.GetProtocolExtra();
        await extra.TsubasaTunAddr.Should().BeEqualTo("10.9.0.0/24");
        await extra.TsubasaLook.Should().BeEqualTo("quic");
        await extra.TsubasaObfs.Should().BeEqualTo("tls");
        await extra.TsubasaTransport.Should().BeEqualTo("faketcp-auto");
        await extra.TsubasaPaths.Should().BeEqualTo(8);
        await extra.TsubasaFec.Should().BeFalse();
        await extra.TsubasaVia.Should().BeEqualTo("relay-1");
        await extra.TsubasaAlso.Should().BeEqualTo("backup-2");
    }

    [Test]
    public async Task CoreConfigYamabikoService_GeneratesValidTomlAndTogglesObfs()
    {
        var quicNode = new ProfileItem
        {
            IndexId = "tsb-1",
            ConfigType = EConfigType.Tsubasa,
            CoreType = ECoreType.yamabiko,
            Address = "61.124.62.182",
            Port = 15300,
            Password = "pw\"\\1",
            Sni = "www.cloudflare.com",
        };
        quicNode.SetProtocolExtra(new ProtocolExtraItem
        {
            TsubasaTunAddr = "10.9.0.0/24",
            TsubasaLook = "quic",
            TsubasaObfs = "tls",
        });

        var qCtx = new CoreConfigContext { Node = quicNode, RunCoreType = ECoreType.yamabiko, InternalSocksPort = 34567 };
        var qRes = new CoreConfigYamabikoService(qCtx).GenerateClientConfigContent();
        await qRes.Success.Should().BeTrue();
        var qToml = qRes.Data!.ToString()!;

        // Top-level keys must appear before [fec] / [obfs].
        var fecIdx = qToml.IndexOf("[fec]", StringComparison.Ordinal);
        await qToml.IndexOf("mode = \"proxy\"", StringComparison.Ordinal).Should().BeLessThan(fecIdx);
        await qToml.IndexOf("socks-listen = \"127.0.0.1:34567\"", StringComparison.Ordinal).Should().BeLessThan(fecIdx);
        await qToml.Contains("password = \"pw\\\"\\\\1\"").Should().BeTrue();
        await qToml.Contains("look = \"quic\"").Should().BeTrue();
        await qToml.Contains("look-name = \"www.cloudflare.com\"").Should().BeTrue();
        await qToml.Contains("[obfs]\nenabled = false\nprefix = \"none\"").Should().BeTrue();
        // .0/24 subnet must be mapped deterministically to host octet 2..254.
        var tunMatch = Regex.Match(qToml, @"tun-addr = ""10\.9\.0\.(\d+)/24""");
        await tunMatch.Success.Should().BeTrue();
        var hostOctet = int.Parse(tunMatch.Groups[1].Value);
        await (hostOctet is >= 2 and <= 254).Should().BeTrue();
        var resolvedAgain = CoreConfigYamabikoService.ResolveTunAddr("10.9.0.0/24", "tsb-1");
        await resolvedAgain.Should().BeEqualTo($"10.9.0.{hostOctet}/24");
        await CoreConfigYamabikoService.ResolveTunAddr("10.9.0.42/24", "tsb-1").Should().BeEqualTo("10.9.0.42/24");

        // Without look, obfs=tls should be enabled and fec=false respected.
        var obfsNode = new ProfileItem
        {
            IndexId = "tsb-2",
            ConfigType = EConfigType.Tsubasa,
            CoreType = ECoreType.yamabiko,
            Address = "2001:db8::5",
            Port = 15300,
            Password = "abc",
        };
        obfsNode.SetProtocolExtra(new ProtocolExtraItem { TsubasaObfs = "tls", TsubasaFec = false, TsubasaPaths = 2 });
        var oCtx = new CoreConfigContext { Node = obfsNode, RunCoreType = ECoreType.yamabiko, InternalSocksPort = 34568 };
        var oToml = new CoreConfigYamabikoService(oCtx).GenerateClientConfigContent().Data!.ToString()!;
        await oToml.Contains("server = \"[2001:db8::5]:15300\"").Should().BeTrue();
        await oToml.Contains("paths = 2").Should().BeTrue();
        await oToml.Contains("[fec]\nenabled = false").Should().BeTrue();
        await oToml.Contains("[obfs]\nenabled = true\nprefix = \"tls\"").Should().BeTrue();
    }

    [Test]
    public async Task BuildAll_Tsubasa_CreatesPreSocksAndProtectsYamabikoAndSni()
    {
        ServiceLib.Helper.SQLiteHelper.Instance.CreateTable<FullConfigTemplateItem>();
        ServiceLib.Helper.SQLiteHelper.Instance.CreateTable<DNSItem>();
        ServiceLib.Helper.SQLiteHelper.Instance.CreateTable<RoutingItem>();
        ServiceLib.Helper.SQLiteHelper.Instance.CreateTable<SubItem>();

        var config = CoreConfigTestFactory.CreateConfig(ECoreType.Xray);
        config.TunModeItem.EnableTun = false;
        CoreConfigTestFactory.BindAppManagerConfig(config);

        var node = new ProfileItem
        {
            IndexId = "tsb-build-1",
            ConfigType = EConfigType.Tsubasa,
            CoreType = ECoreType.yamabiko,
            Address = "tsb.example.com",
            Port = 15300,
            Password = "secret",
            Sni = "www.cloudflare.com",
        };

        var result = await CoreConfigContextBuilder.BuildAll(config, node);
        await result.Success.Should().BeTrue();
        await result.MainResult.Context.RunCoreType.Should().BeEqualTo(ECoreType.yamabiko);
        await result.MainResult.Context.InternalSocksPort.HasValue.Should().BeTrue();
        await result.PreSocksResult.Should().NotBeNull();
        await result.PreSocksResult!.Context.Node.ConfigType.Should().BeEqualTo(EConfigType.SOCKS);
        await result.PreSocksResult.Context.Node.Port.Should().BeEqualTo(result.MainResult.Context.InternalSocksPort!.Value);
        await result.PreSocksResult.Context.ProtectCoreTypeList.Should().Contain(ECoreType.yamabiko);
        await result.PreSocksResult.Context.ProtectDomainList.Should().Contain("tsb.example.com");
        await result.PreSocksResult.Context.ProtectDomainList.Should().Contain("www.cloudflare.com");
    }

    [Test]
    public async Task CoreInfoManager_YamabikoRegistrationAndTwoPartVersionRegex()
    {
        var info = CoreInfoManager.Instance.GetCoreInfo(ECoreType.yamabiko);
        await info.Should().NotBeNull();
        await info!.CoreExes.Should().Contain("yamabiko");
        await info.Arguments.Should().BeEqualTo("-config {0}");
        await info.VersionArg.Should().BeEqualTo("-version");
        await CoreInfoManager.Instance.IsCheckUpdateSupported(ECoreType.yamabiko).Should().BeTrue();
        await CoreInfoManager.Instance.GetCheckUpdateCoreTypes().Should().Contain(ECoreType.yamabiko);

        var regexMethod = typeof(CoreInfoManager).GetMethod("SemVerRegex", BindingFlags.Static | BindingFlags.NonPublic)!;
        var regex = (Regex)regexMethod.Invoke(null, null)!;
        var match = regex.Match("yamabiko 312.25 (wire protocol 2; go1.27.5 windows/amd64; fec gfni512)");
        await match.Success.Should().BeTrue();
        await match.Groups["version"].Value.Should().BeEqualTo("312.25");

        var semVer = new SemanticVersion("v312.25");
        var url = string.Format(info.DownloadUrlWin64!, semVer, semVer.ToString().RemovePrefix("v"));
        await url.Should().EndWith("/download/v312.25/yamabiko-312.25-windows-amd64.zip");
    }

    [Test]
    public async Task NodeValidator_Tsubasa_AcceptsYamabikoAndRejectsOthers()
    {
        var valid = new ProfileItem
        {
            ConfigType = EConfigType.Tsubasa,
            CoreType = ECoreType.yamabiko,
            Address = "61.124.62.182",
            Port = 15300,
            Password = "pw",
        };
        await NodeValidator.Validate(valid, ECoreType.yamabiko).Success.Should().BeTrue();
        await NodeValidator.Validate(valid, ECoreType.Xray).Success.Should().BeFalse();
        await NodeValidator.Validate(valid, ECoreType.sing_box).Success.Should().BeFalse();

        var emptyPw = new ProfileItem
        {
            ConfigType = EConfigType.Tsubasa,
            CoreType = ECoreType.yamabiko,
            Address = "61.124.62.182",
            Port = 15300,
            Password = "",
        };
        await NodeValidator.Validate(emptyPw, ECoreType.yamabiko).Success.Should().BeFalse();
    }
}
