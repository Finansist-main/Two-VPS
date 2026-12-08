using System.Text.Json;
using System.Text.Json.Nodes;

namespace TwoVps.Core;

/// <summary>
/// Конфигурации sing-box. Клиент знает только VPS1: у него два пользователя на VPS1,
/// «direct» (выход с VPS1) и «chain» (VPS1 пересылает на VPS2). Адреса VPS2 в клиенте нет.
/// </summary>
public static class SingBoxConfig
{
    public const string TunName = "TwoVps";
    public const string TunAddress = "172.19.0.1";
    public const string Flow = "xtls-rprx-vision";
    public const string PublicDns = "1.1.1.1";

    /// <summary>Конфигурация клиента на компьютере. clashPort и clashSecret: локальная проверка серверов для службы.</summary>
    public static string Client(Settings s, Secrets k, string logPath, int clashPort, string clashSecret)
    {
        if (s.Vps1 is null) throw new InvalidOperationException("VPS1 не настроен.");
        var v = s.Vps1;
        var apps = new JsonArray(s.SelectedApps.Select(a => (JsonNode)a).ToArray());

        JsonObject Vless(string tag, string uuid) => new()
        {
            ["type"] = "vless", ["tag"] = tag, ["server"] = v.Address, ["server_port"] = v.Port,
            ["uuid"] = uuid, ["flow"] = Flow, ["packet_encoding"] = "xudp",
            ["tls"] = new JsonObject
            {
                ["enabled"] = true, ["server_name"] = v.ServerName,
                ["utls"] = new JsonObject { ["enabled"] = true, ["fingerprint"] = "chrome" },
                ["reality"] = new JsonObject { ["enabled"] = true, ["public_key"] = v.PublicKey, ["short_id"] = v.ShortId },
            },
        };

        var rules = new JsonArray
        {
            new JsonObject { ["action"] = "sniff" },
            new JsonObject { ["protocol"] = "dns", ["action"] = "hijack-dns" },
            new JsonObject { ["ip_version"] = 6, ["action"] = "reject" },
        };
        if (apps.Count > 0)
            rules.Add(new JsonObject { ["process_path"] = apps.DeepClone(), ["outbound"] = "direct" });

        var dnsRules = new JsonArray();
        if (apps.Count > 0)
            dnsRules.Add(new JsonObject { ["process_path"] = apps.DeepClone(), ["server"] = "dns-direct" });

        var root = new JsonObject
        {
            ["log"] = new JsonObject { ["level"] = "info", ["output"] = logPath, ["timestamp"] = true },
            ["dns"] = new JsonObject
            {
                ["servers"] = new JsonArray
                {
                    new JsonObject { ["type"] = "udp", ["tag"] = "dns-chain", ["server"] = PublicDns, ["detour"] = "chain" },
                    new JsonObject { ["type"] = "udp", ["tag"] = "dns-direct", ["server"] = PublicDns, ["detour"] = "direct" },
                },
                ["rules"] = dnsRules,
                ["final"] = "dns-chain",
                ["strategy"] = "ipv4_only",
            },
            ["inbounds"] = new JsonArray
            {
                new JsonObject
                {
                    ["type"] = "tun", ["tag"] = "tun-in", ["interface_name"] = TunName,
                    ["address"] = new JsonArray($"{TunAddress}/30"),
                    ["auto_route"] = true, ["strict_route"] = true, ["stack"] = "mixed",
                },
            },
            ["outbounds"] = new JsonArray { Vless("direct", k.DirectUserId), Vless("chain", k.ChainUserId) },
            ["route"] = new JsonObject
            {
                ["rules"] = rules, ["final"] = "chain",
                ["auto_detect_interface"] = true, ["find_process"] = true,
            },
            ["experimental"] = new JsonObject
            {
                ["clash_api"] = new JsonObject { ["external_controller"] = $"127.0.0.1:{clashPort}", ["secret"] = clashSecret },
            },
        };
        return root.ToJsonString(Indented);
    }

    /// <summary>
    /// VPS1: вход VLESS Reality для двух пользователей; «direct» выходит сразу, «chain» уходит на VPS2.
    /// Ключи Reality для VPS2 хранятся только на VPS1.
    /// </summary>
    public static string Vps1Server(int port, string serverName, string privateKey, string shortId,
        string directUserId, string chainUserId, TunnelEndpoint vps2, string vps2UserId)
    {
        var root = new JsonObject
        {
            ["log"] = new JsonObject { ["level"] = "warn" },
            ["inbounds"] = new JsonArray { RealityInbound(port, serverName, privateKey, shortId, ("direct", directUserId), ("chain", chainUserId)) },
            ["outbounds"] = new JsonArray
            {
                new JsonObject { ["type"] = "direct", ["tag"] = "out" },
                new JsonObject
                {
                    ["type"] = "vless", ["tag"] = "vps2", ["server"] = vps2.Address, ["server_port"] = vps2.Port,
                    ["uuid"] = vps2UserId, ["flow"] = Flow, ["packet_encoding"] = "xudp",
                    ["tls"] = new JsonObject
                    {
                        ["enabled"] = true, ["server_name"] = vps2.ServerName,
                        ["utls"] = new JsonObject { ["enabled"] = true, ["fingerprint"] = "chrome" },
                        ["reality"] = new JsonObject { ["enabled"] = true, ["public_key"] = vps2.PublicKey, ["short_id"] = vps2.ShortId },
                    },
                },
            },
            ["route"] = new JsonObject
            {
                ["rules"] = new JsonArray { new JsonObject { ["auth_user"] = new JsonArray("chain"), ["outbound"] = "vps2" } },
                ["final"] = "out",
            },
        };
        return root.ToJsonString(Indented);
    }

    /// <summary>VPS2: вход VLESS Reality для одного пользователя (VPS1), выход в интернет.</summary>
    public static string Vps2Server(int port, string serverName, string privateKey, string shortId, string vps1UserId)
    {
        var root = new JsonObject
        {
            ["log"] = new JsonObject { ["level"] = "warn" },
            ["inbounds"] = new JsonArray { RealityInbound(port, serverName, privateKey, shortId, ("vps1", vps1UserId)) },
            ["outbounds"] = new JsonArray { new JsonObject { ["type"] = "direct", ["tag"] = "out" } },
            ["route"] = new JsonObject { ["final"] = "out" },
        };
        return root.ToJsonString(Indented);
    }

    static JsonObject RealityInbound(int port, string serverName, string privateKey, string shortId, params (string Name, string Uuid)[] users) => new()
    {
        ["type"] = "vless", ["tag"] = "in", ["listen"] = "::", ["listen_port"] = port,
        ["users"] = new JsonArray(users.Select(u => (JsonNode)new JsonObject { ["name"] = u.Name, ["uuid"] = u.Uuid, ["flow"] = Flow }).ToArray()),
        ["tls"] = new JsonObject
        {
            ["enabled"] = true, ["server_name"] = serverName,
            ["reality"] = new JsonObject
            {
                ["enabled"] = true,
                ["handshake"] = new JsonObject { ["server"] = serverName, ["server_port"] = 443 },
                ["private_key"] = privateKey,
                ["short_id"] = new JsonArray(shortId),
            },
        },
    };

    static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };
}
