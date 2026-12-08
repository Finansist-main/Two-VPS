using System.Net;

namespace TwoVps.Core;

public enum FilterAction { Block, Permit }
public enum FilterDirection { Outbound, Inbound }

/// <summary>Один фильтр WFP в виде данных: служба переводит его в вызовы Windows (Guard), тесты проверяют сам набор.</summary>
public sealed record FilterSpec(
    string Name,
    FilterAction Action,
    FilterDirection Direction,
    bool V6,
    string? AppPath = null,          // программа
    IPNetwork? Remote = null,        // удалённый адрес или сеть
    IPAddress? Local = null,         // локальный адрес (адрес туннеля)
    int? Protocol = null,            // 6 TCP, 17 UDP
    int? RemotePort = null,
    int? LocalPort = null,
    bool Loopback = false);

/// <summary>
/// Аварийный выключатель. Свой подуровень WFP с наивысшим весом: правила брандмауэра Windows
/// и чужих программ (в том числе «разрешить всё») его не отменяют. Фильтры постоянные и действуют при загрузке.
/// Разрешено только: sing-box к VPS1, всё через туннель (адрес 172.19.0.1), петля, раздача адресов (DHCP)
/// и при настройке локальная сеть без DNS.
/// </summary>
public static class FilterPlan
{
    public const int Tcp = 6, Udp = 17;

    static readonly IPNetwork[] Lan =
    [
        IPNetwork.Parse("10.0.0.0/8"), IPNetwork.Parse("172.16.0.0/12"), IPNetwork.Parse("192.168.0.0/16"),
        IPNetwork.Parse("169.254.0.0/16"), IPNetwork.Parse("224.0.0.0/4"), IPNetwork.Parse("255.255.255.255/32"),
    ];

    /// <param name="tunnelOnly">
    /// Если задан, туннель открыт только этим программам (службе и sing-box). Так служба держит выход закрытым,
    /// пока не убедится, что sing-box различает программы: иначе выбранная программа ушла бы в цепочку.
    /// </param>
    public static IReadOnlyList<FilterSpec> Build(IPAddress vps1, int vps1Port, string singBoxPath, bool allowLan,
        IReadOnlyList<string>? tunnelOnly = null)
    {
        if (vps1.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork)
            throw new ArgumentException("Адрес VPS1 должен быть IPv4: IPv6 в первой версии закрыт.");
        var tun = IPAddress.Parse(SingBoxConfig.TunAddress);
        var vps1Net = new IPNetwork(vps1, 32);
        var list = new List<FilterSpec>();
        foreach (var dir in new[] { FilterDirection.Outbound, FilterDirection.Inbound })
        {
            // Всё, что не разрешено ниже, закрыто. IPv6 закрыт целиком, кроме петли.
            list.Add(new("Закрыть IPv4", FilterAction.Block, dir, false));
            list.Add(new("Закрыть IPv6", FilterAction.Block, dir, true));
            list.Add(new("Петля IPv4", FilterAction.Permit, dir, false, Loopback: true));
            list.Add(new("Петля IPv6", FilterAction.Permit, dir, true, Loopback: true));
            if (tunnelOnly is null) list.Add(new("Туннель", FilterAction.Permit, dir, false, Local: tun));
            else foreach (var app in tunnelOnly) list.Add(new("Туннель для проверки", FilterAction.Permit, dir, false, AppPath: app, Local: tun));
        }
        list.Add(new("sing-box к VPS1", FilterAction.Permit, FilterDirection.Outbound, false,
            AppPath: singBoxPath, Remote: vps1Net, Protocol: Tcp, RemotePort: vps1Port));
        list.Add(new("Раздача адресов (DHCP)", FilterAction.Permit, FilterDirection.Outbound, false, Protocol: Udp, LocalPort: 68, RemotePort: 67));
        list.Add(new("Раздача адресов (DHCP) ответ", FilterAction.Permit, FilterDirection.Inbound, false, Protocol: Udp, LocalPort: 68));
        if (allowLan)
        {
            // DNS в локальную сеть закрыт и при открытой локальной сети: иначе адреса сайтов узнаёт роутер провайдера.
            foreach (var proto in new[] { Tcp, Udp })
                foreach (var net in Lan)
                    list.Add(new("Без DNS в локальную сеть", FilterAction.Block, FilterDirection.Outbound, false, Remote: net, Protocol: proto, RemotePort: 53));
            foreach (var net in Lan)
                foreach (var dir in new[] { FilterDirection.Outbound, FilterDirection.Inbound })
                    list.Add(new("Локальная сеть", FilterAction.Permit, dir, false, Remote: net));
        }
        if (Lan.Any(n => n.Contains(vps1)))
            throw new ArgumentException("Адрес VPS1 попадает в локальную сеть: так защита ненадёжна.");
        return list;
    }

    /// <summary>
    /// Вес внутри подуровня: чем точнее правило, тем выше. Запреты DNS выше разрешения локальной сети,
    /// разрешения выше общих запретов.
    /// </summary>
    public static byte Weight(FilterSpec f) =>
        f.Action == FilterAction.Block && f.RemotePort == 53 ? (byte)14
        : f.Action == FilterAction.Permit ? (byte)(f.AppPath is not null || f.Loopback || f.Local is not null ? 12 : 10)
        : (byte)0;
}
