using System.Diagnostics;
using System.Net;
using System.Text.Json.Nodes;
using TwoVps.Core;

namespace TwoVps.Core.Tests;

public class SingBoxConfigTests
{
    static readonly Settings S = new()
    {
        Vps1 = new TunnelEndpoint("203.0.113.1", 443, "www.microsoft.com", "pubkey1", "0123abcd"),
        Vps1Ssh = new SshAccess("203.0.113.1", 22, "root", null),
        Vps2Ssh = new SshAccess("198.51.100.77", 22, "root", null),
        SelectedApps = [@"C:\Program Files\App\app.exe"],
    };
    static readonly Secrets K = new("11111111-1111-1111-1111-111111111111", "22222222-2222-2222-2222-222222222222", "key");

    static JsonNode Client(Settings? s = null) => JsonNode.Parse(SingBoxConfig.Client(s ?? S, K, @"C:\log.txt", 9090, "sec"))!;

    [Fact]
    public void Client_never_contains_vps2_address()
    {
        var json = SingBoxConfig.Client(S, K, @"C:\log.txt", 9090, "sec");
        Assert.DoesNotContain("198.51.100.77", json);
    }

    [Fact]
    public void Selected_apps_go_direct_and_everything_else_to_chain()
    {
        var route = Client()["route"]!;
        Assert.Equal("chain", (string?)route["final"]);
        var appRule = route["rules"]!.AsArray().Single(r => r!["process_path"] is not null)!;
        Assert.Equal("direct", (string?)appRule["outbound"]);
        Assert.Equal(@"C:\Program Files\App\app.exe", (string?)appRule["process_path"]![0]);
    }

    [Fact]
    public void Dns_follows_the_traffic_path_and_ipv6_is_rejected()
    {
        var c = Client();
        Assert.Equal("dns-chain", (string?)c["dns"]!["final"]);
        Assert.Equal("dns-direct", (string?)c["dns"]!["rules"]![0]!["server"]);
        Assert.Equal("ipv4_only", (string?)c["dns"]!["strategy"]);
        Assert.Contains(c["route"]!["rules"]!.AsArray(), r => (int?)r!["ip_version"] == 6 && (string?)r["action"] == "reject");
        Assert.Contains(c["route"]!["rules"]!.AsArray(), r => (string?)r!["action"] == "hijack-dns");
        Assert.True((bool)c["inbounds"]![0]!["strict_route"]!);
    }

    [Fact]
    public void Without_selected_apps_there_is_no_empty_process_rule()
    {
        var c = Client(new Settings { Vps1 = S.Vps1, Vps1Ssh = S.Vps1Ssh, Vps2Ssh = S.Vps2Ssh });
        Assert.DoesNotContain(c["route"]!["rules"]!.AsArray(), r => r!["process_path"] is not null);
        Assert.Empty(c["dns"]!["rules"]!.AsArray());
    }

    [Fact]
    public void Vps1_sends_only_chain_user_to_vps2()
    {
        var v2 = new TunnelEndpoint("198.51.100.77", 8443, "www.apple.com", "pub2", "aa");
        var c = JsonNode.Parse(SingBoxConfig.Vps1Server(443, "www.microsoft.com", "priv1", "0123abcd", "u-direct", "u-chain", v2, "u-vps2"))!;
        var rule = c["route"]!["rules"]![0]!;
        Assert.Equal("chain", (string?)rule["auth_user"]![0]);
        Assert.Equal("vps2", (string?)rule["outbound"]);
        Assert.Equal("out", (string?)c["route"]!["final"]);
    }

    /// <summary>Настоящая проверка sing-box: конфигурации клиента, VPS1 и VPS2 принимаются программой.</summary>
    [Fact]
    public void All_configs_pass_sing_box_check()
    {
        var exe = SingBox.Find();
        if (exe is null) { Assert.Skip("sing-box.exe не найден (переменная TWOVPS_SINGBOX)"); return; }
        var (priv, pub) = SingBox.RealityKeypair(exe);
        var s = new Settings { Vps1 = new TunnelEndpoint("203.0.113.1", 443, "www.microsoft.com", pub, "0123abcd"), SelectedApps = S.SelectedApps };
        var id1 = Guid.NewGuid().ToString(); var id2 = Guid.NewGuid().ToString(); var id3 = Guid.NewGuid().ToString();
        SingBox.Check(exe, SingBoxConfig.Client(s, new Secrets(id1, id2, "k"), Path.Combine(Path.GetTempPath(), "tv.log"), 19090, "sec"));
        SingBox.Check(exe, SingBoxConfig.Vps1Server(443, "www.microsoft.com", priv, "0123abcd", id1, id2,
            new TunnelEndpoint("198.51.100.77", 8443, "www.apple.com", pub, "ab12"), id3));
        SingBox.Check(exe, SingBoxConfig.Vps2Server(8443, "www.apple.com", priv, "ab12", id3));
    }
}

public class SettingsTests
{
    [Fact]
    public void Roundtrip_normalizes_and_deduplicates_apps()
    {
        var s = new Settings { SelectedApps = [@"C:\A\b.exe", @"""c:\a\B.EXE""", " ", @"C:\x\..\A\b.exe"] };
        var back = Settings.FromJson(s.ToJson());
        Assert.Equal([@"C:\A\b.exe"], back.SelectedApps);
        Assert.True(back.AllowLan);
    }

    [Fact]
    public void Newer_version_is_refused()
    {
        Assert.Throws<InvalidDataException>(() => Settings.FromJson("""{"version": 99}"""));
    }

    [Fact]
    public void Save_is_atomic_and_loads_back()
    {
        var p = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString(), "settings.json");
        new Settings { AllowLan = false }.Save(p);
        Assert.False(Settings.Load(p).AllowLan);
        Assert.False(File.Exists(p + ".tmp"));
    }
}

public class ProtectionTests
{
    [Theory]
    [InlineData(false, true, true, true, ProtectionState.Off)]
    [InlineData(true, false, true, true, ProtectionState.Recovering)]
    [InlineData(true, true, true, true, ProtectionState.Protected)]
    [InlineData(true, true, true, false, ProtectionState.Vps2Down)]
    [InlineData(true, true, false, true, ProtectionState.Vps1Down)]
    [InlineData(true, true, false, false, ProtectionState.Vps1Down)]
    public void Table_from_section_2(bool enabled, bool ready, bool v1, bool v2, ProtectionState want) =>
        Assert.Equal(want, Protection.Evaluate(enabled, ready, v1, v2));

    [Fact]
    public void Filters_stay_in_every_state_except_off()
    {
        foreach (var s in Enum.GetValues<ProtectionState>())
            Assert.Equal(s != ProtectionState.Off, Protection.FiltersRequired(s));
    }
}

public class FilterPlanTests
{
    static readonly IPAddress Vps1 = IPAddress.Parse("203.0.113.1");
    const string Sb = @"C:\Program Files\TwoVps\sing-box.exe";

    [Fact]
    public void Only_sing_box_may_reach_the_internet_and_only_vps1()
    {
        var plan = FilterPlan.Build(Vps1, 443, Sb, allowLan: true);
        var internetPermits = plan.Where(f => f.Action == FilterAction.Permit && f.Remote is { } r
            && !IPNetwork.Parse("10.0.0.0/8").Contains(r.BaseAddress) && !IPNetwork.Parse("172.16.0.0/12").Contains(r.BaseAddress)
            && !IPNetwork.Parse("192.168.0.0/16").Contains(r.BaseAddress) && !IPNetwork.Parse("169.254.0.0/16").Contains(r.BaseAddress)
            && !IPNetwork.Parse("224.0.0.0/4").Contains(r.BaseAddress) && !r.BaseAddress.Equals(IPAddress.Broadcast)).ToList();
        var p = Assert.Single(internetPermits);
        Assert.Equal(Sb, p.AppPath);
        Assert.Equal(443, p.RemotePort);
        Assert.Equal(FilterPlan.Tcp, p.Protocol);
    }

    [Fact]
    public void Ipv6_is_blocked_both_ways_and_only_loopback_permitted()
    {
        var plan = FilterPlan.Build(Vps1, 443, Sb, true);
        Assert.Equal(2, plan.Count(f => f.V6 && f.Action == FilterAction.Block));
        Assert.All(plan.Where(f => f.V6 && f.Action == FilterAction.Permit), f => Assert.True(f.Loopback));
    }

    [Fact]
    public void Lan_off_means_no_lan_permits()
    {
        var plan = FilterPlan.Build(Vps1, 443, Sb, allowLan: false);
        Assert.DoesNotContain(plan, f => f.Name == "Локальная сеть");
        Assert.DoesNotContain(plan, f => f.Action == FilterAction.Permit && f.Remote is not null && f.AppPath is null);
    }

    [Fact]
    public void Lan_dns_block_outweighs_lan_permit_and_permits_outweigh_block_all()
    {
        var plan = FilterPlan.Build(Vps1, 443, Sb, true);
        var dns = plan.First(f => f.RemotePort == 53);
        var lan = plan.First(f => f.Name == "Локальная сеть");
        var all = plan.First(f => f.Name == "Закрыть IPv4");
        Assert.True(FilterPlan.Weight(dns) > FilterPlan.Weight(lan));
        Assert.True(FilterPlan.Weight(lan) > FilterPlan.Weight(all));
        Assert.All(plan.Where(f => f.Action == FilterAction.Permit), f => Assert.True(FilterPlan.Weight(f) > FilterPlan.Weight(all)));
    }

    [Fact]
    public void Until_check_tunnel_is_open_only_to_listed_programs()
    {
        const string Svc = @"C:\Program Files\TwoVps\TwoVps.Service.exe";
        var open = FilterPlan.Build(Vps1, 443, Sb, true);
        var closed = FilterPlan.Build(Vps1, 443, Sb, true, [Sb, Svc]);
        Assert.Equal(2, open.Count(f => f.Local is not null && f.AppPath is null));
        var tun = closed.Where(f => f.Local is not null).ToList();
        Assert.Equal(4, tun.Count);
        Assert.All(tun, f => Assert.Contains(f.AppPath, new[] { Sb, Svc }));
    }

    [Fact]
    public void Bad_vps1_addresses_are_refused()
    {
        Assert.Throws<ArgumentException>(() => FilterPlan.Build(IPAddress.Parse("2001:db8::1"), 443, Sb, true));
        Assert.Throws<ArgumentException>(() => FilterPlan.Build(IPAddress.Parse("192.168.1.10"), 443, Sb, false));
    }
}

public class RedactorTests
{
    [Fact]
    public void Hides_secrets_uuids_keys_and_server_addresses()
    {
        var r = new Redactor(["203.0.113.1", "supersecret"]);
        var text = """
            connect 203.0.113.1:443 uuid 11111111-2222-3333-4444-555555555555 supersecret
            {"private_key": "abc", "short_id":"ff"}
            -----BEGIN OPENSSH PRIVATE KEY-----
            AAAA
            -----END OPENSSH PRIVATE KEY-----
            """;
        var c = r.Clean(text);
        Assert.DoesNotContain("203.0.113.1", c);
        Assert.DoesNotContain("11111111-2222", c);
        Assert.DoesNotContain("supersecret", c);
        Assert.DoesNotContain("abc", c);
        Assert.DoesNotContain("AAAA", c);
        Assert.Contains("connect ***:443", c);
    }
}

public class SecretStoreTests
{
    [Fact]
    public void Roundtrip_and_file_is_not_plain_text()
    {
        var p = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString(), "secrets.bin");
        var s = new Secrets("id-direct-123", "id-chain-456", "PRIVATE");
        SecretStore.Save(p, s);
        Assert.Equal(s, SecretStore.Load(p));
        Assert.DoesNotContain("id-direct-123", File.ReadAllText(p));
    }
}

/// <summary>Вызовы настоящего sing-box для тестов.</summary>
static class SingBox
{
    public static string? Find()
    {
        var env = Environment.GetEnvironmentVariable("TWOVPS_SINGBOX");
        if (!string.IsNullOrEmpty(env) && File.Exists(env)) return env;
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
        {
            var p = Path.Combine(d.FullName, "tools", "sing-box", "sing-box.exe");
            if (File.Exists(p)) return p;
        }
        return null;
    }

    public static (string Priv, string Pub) RealityKeypair(string exe)
    {
        var o = Run(exe, "generate reality-keypair");
        string Get(string k) => o.Split('\n').First(l => l.StartsWith(k)).Split(':', 2)[1].Trim();
        return (Get("PrivateKey"), Get("PublicKey"));
    }

    public static void Check(string exe, string json)
    {
        var f = Path.Combine(Path.GetTempPath(), $"tv-{Guid.NewGuid():N}.json");
        File.WriteAllText(f, json);
        try { Run(exe, $"check -c \"{f}\""); } finally { File.Delete(f); }
    }

    static string Run(string exe, string args)
    {
        var p = Process.Start(new ProcessStartInfo(exe, args) { RedirectStandardOutput = true, RedirectStandardError = true })!;
        var o = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
        p.WaitForExit();
        Assert.True(p.ExitCode == 0, $"sing-box {args}: {o}");
        return o;
    }
}
