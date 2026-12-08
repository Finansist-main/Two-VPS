using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace TwoVps.Core.Server;

/// <summary>Что пользователь ввёл для одного сервера. Пароль живёт только в памяти на время мастера.</summary>
public sealed record ServerLogin(string Host, int SshPort, string User, string? Password, string? KeyFile, string? KnownFingerprint = null);

/// <summary>
/// Мастер настройки серверов (раздел 4 ТЗ). К VPS2 подключается только через VPS1 (переход SSH).
/// Повторный запуск безопасен: скрипт на сервере доделывает недостающее.
/// </summary>
public sealed class ServerWizard(Func<string, string, bool> confirmFingerprint, Action<string> progress)
{
    public int TunnelPort { get; init; } = 443;
    /// <summary>Сайт для маскировки; если не задан, мастер выбирает его сам (см. <see cref="Disguises"/>).</summary>
    public string? Vps1ServerName { get; init; }
    public string? Vps2ServerName { get; init; }

    /// <summary>
    /// Крупные сайты с TLS 1.3, под которые маскируется туннель. Каждый сервер получает случайный из них:
    /// одинаковый у всех пользователей сайт помогал бы распознавать программу. Порт остаётся 443, как у обычных сайтов.
    /// </summary>
    public static readonly string[] Disguises =
    [
        "www.microsoft.com", "www.apple.com", "dl.google.com", "www.amazon.com", "www.samsung.com", "www.nvidia.com",
        "www.amd.com", "www.intel.com", "www.oracle.com", "www.mozilla.org", "www.bing.com", "www.yahoo.com",
    ];

    public sealed record Result(Settings Settings, Secrets Secrets);

    public Result Run(ServerLogin vps1, ServerLogin vps2, Secrets? old)
    {
        var sshKey = old?.SshPrivateKey is { Length: > 0 } k ? k : SshKeys.NewPrivateKeyPem();
        var authorized = SshKeys.AuthorizedKeyLine(sshKey, "twovps");
        var direct = Guid.NewGuid().ToString(); var chain = Guid.NewGuid().ToString(); var vps2User = Guid.NewGuid().ToString();

        progress("Подключение к VPS1");
        var vps1Ip = ResolveV4(vps1.Host);
        string fp1 = "", fp2 = "";
        using var c1 = Connect(vps1, vps1.Host, vps1.SshPort, "VPS1", f => fp1 = f);
        progress("Подключение к VPS2 через VPS1");
        using var fwd = new ForwardedPortLocal("127.0.0.1", 0, vps2.Host, (uint)vps2.SshPort);
        c1.AddForwardedPort(fwd); fwd.Start();
        try
        {
            using var c2 = Connect(vps2, "127.0.0.1", (int)fwd.BoundPort, "VPS2", f => fp2 = f);
            var sudo1 = Sudo(vps1); var sudo2 = Sudo(vps2);

            progress("Установка ключа программы на серверы");
            foreach (var (c, login) in new[] { (c1, vps1), (c2, vps2) })
                Exec(c, $"umask 077; mkdir -p ~/.ssh; touch ~/.ssh/authorized_keys; grep -qxF '{authorized}' ~/.ssh/authorized_keys || echo '{authorized}' >> ~/.ssh/authorized_keys", login.Host);

            foreach (var c in new[] { c1, c2 }) Upload(c);

            progress("Настройка VPS2");
            var vps1AsSeen = Exec(c2, "echo ${SSH_CLIENT%% *}", "VPS2").Trim();
            // Подключение к VPS2 пришло с VPS1: этот адрес и есть «единственный, кому можно» на VPS2.
            if (!IPAddress.TryParse(vps1AsSeen, out var allowIp) || allowIp.AddressFamily != AddressFamily.InterNetwork)
                throw new InvalidOperationException($"VPS2 не увидел IPv4-адрес VPS1 (получено «{vps1AsSeen}»).");
            progress("Выбор сайтов для маскировки");
            var sni2 = Vps2ServerName ?? PickServerName(c2, "VPS2", null);
            var sni1 = Vps1ServerName ?? PickServerName(c1, "VPS1", sni2);
            var (pub2, sid2) = Prepare(c2, sudo2, "VPS2");
            Apply(c2, sudo2, SingBoxConfig.Vps2Server(TunnelPort, sni2, "__PRIVATE_KEY__", sid2, vps2User), allowIp.ToString(), "VPS2");

            progress("Настройка VPS1");
            var (pub1, sid1) = Prepare(c1, sudo1, "VPS1");
            var vps2Endpoint = new TunnelEndpoint(vps2.Host, TunnelPort, sni2, pub2, sid2);
            Apply(c1, sudo1, SingBoxConfig.Vps1Server(TunnelPort, sni1, "__PRIVATE_KEY__", sid1, direct, chain, vps2Endpoint, vps2User), null, "VPS1");

            progress("Готово");
            var settings = new Settings
            {
                Vps1 = new TunnelEndpoint(vps1Ip.ToString(), TunnelPort, sni1, pub1, sid1),
                Vps1Ssh = new SshAccess(vps1.Host, vps1.SshPort, vps1.User, fp1),
                Vps2Ssh = new SshAccess(vps2.Host, vps2.SshPort, vps2.User, fp2),
            };
            return new Result(settings, new Secrets(direct, chain, sshKey));
        }
        finally { fwd.Stop(); c1.RemoveForwardedPort(fwd); }
    }

    SshClient Connect(ServerLogin login, string host, int port, string name, Action<string> fingerprint)
    {
        var auth = new List<AuthenticationMethod>();
        if (!string.IsNullOrEmpty(login.KeyFile)) auth.Add(new PrivateKeyAuthenticationMethod(login.User, new PrivateKeyFile(login.KeyFile)));
        if (!string.IsNullOrEmpty(login.Password)) auth.Add(new PasswordAuthenticationMethod(login.User, login.Password));
        if (auth.Count == 0) throw new InvalidOperationException($"{name}: нужен пароль или ключ.");
        var info = new ConnectionInfo(host, port, login.User, [.. auth]) { Timeout = TimeSpan.FromSeconds(20) };
        var c = new SshClient(info);
        c.HostKeyReceived += (_, e) =>
        {
            var fp = "SHA256:" + e.FingerPrintSHA256.TrimEnd('=');
            fingerprint(fp);
            e.CanTrust = login.KnownFingerprint is { } known ? known == fp : confirmFingerprint(name, fp);
        };
        try { c.Connect(); }
        catch (SshConnectionException e) when (e.Message.Contains("Key exchange negotiation failed"))
        { c.Dispose(); throw new InvalidOperationException($"{name}: отпечаток ключа сервера не подтверждён или изменился."); }
        catch (SshAuthenticationException) { c.Dispose(); throw new InvalidOperationException($"{name}: неверный логин, пароль или ключ."); }
        catch (Exception e) when (e is SocketException or SshOperationTimeoutException)
        { c.Dispose(); throw new InvalidOperationException($"{name}: сервер не отвечает ({e.Message})."); }
        return c;
    }

    /// <summary>Случайный сайт из списка, который с этого сервера отвечает по TLS 1.3 (без этого маскировка Reality не работает).</summary>
    static string PickServerName(SshClient c, string name, string? avoid)
    {
        foreach (var host in Disguises.Where(h => h != avoid).OrderBy(_ => RandomNumberGenerator.GetInt32(int.MaxValue)))
        {
            var o = Exec(c, $"timeout 8 openssl s_client -tls1_3 -connect {host}:443 -servername {host} </dev/null 2>/dev/null | grep -c TLSv1.3 || true", name);
            if (int.TryParse(o.Trim(), out var n) && n > 0) return host;
        }
        throw new InvalidOperationException($"{name}: ни один сайт для маскировки не ответил по TLS 1.3. Есть ли у сервера выход в интернет?");
    }

    static string Sudo(ServerLogin l) => l.User == "root" ? "" : "sudo -n ";

    static void Upload(SshClient c)
    {
        var b64 = Convert.ToBase64String(Script());
        Exec(c, $"echo {b64} | base64 -d > /tmp/twovps-setup.sh && chmod 700 /tmp/twovps-setup.sh", c.ConnectionInfo.Host);
    }

    (string Pub, string Sid) Prepare(SshClient c, string sudo, string name)
    {
        var o = Exec(c, $"{sudo}bash /tmp/twovps-setup.sh prepare {TunnelPort}", name);
        string Get(string k) => o.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith(k + "="))?[(k.Length + 1)..]
            ?? throw new InvalidOperationException($"{name}: скрипт не вернул {k}.");
        return (Get("PUBLIC_KEY"), Get("SHORT_ID"));
    }

    void Apply(SshClient c, string sudo, string config, string? allow, string name)
    {
        var b64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(config));
        var o = Exec(c, $"echo {b64} | {sudo}bash /tmp/twovps-setup.sh apply {TunnelPort} {allow}", name);
        if (!o.Contains("OK")) throw new InvalidOperationException($"{name}: настройка не применилась.");
    }

    static string Exec(SshClient c, string command, string name)
    {
        using var cmd = c.CreateCommand(command);
        cmd.CommandTimeout = TimeSpan.FromMinutes(5);
        var output = cmd.Execute();
        if (cmd.ExitStatus != 0)
        {
            var err = cmd.Error.Trim();
            if (err.Contains("sudo:")) err = "нужен вход под root или sudo без пароля";
            throw new InvalidOperationException($"{name}: {err}");
        }
        return output;
    }

    static IPAddress ResolveV4(string host) =>
        IPAddress.TryParse(host, out var ip) && ip.AddressFamily == AddressFamily.InterNetwork ? ip
        : Dns.GetHostAddresses(host).FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork)
          ?? throw new InvalidOperationException($"У {host} нет IPv4-адреса.");

    public static byte[] Script()
    {
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("TwoVps.Core.Server.server-setup.sh")!;
        using var ms = new MemoryStream(); s.CopyTo(ms);
        return ms.ToArray().Where(b => b != '\r').ToArray();
    }
}

/// <summary>Ключ SSH программы: RSA 3072, закрытый в PEM (понимает SSH.NET), открытый строкой для authorized_keys.</summary>
public static class SshKeys
{
    public static string NewPrivateKeyPem()
    {
        using var rsa = RSA.Create(3072);
        return rsa.ExportRSAPrivateKeyPem();
    }

    public static string AuthorizedKeyLine(string privatePem, string comment)
    {
        using var rsa = RSA.Create();
        rsa.ImportFromPem(privatePem);
        var p = rsa.ExportParameters(false);
        using var ms = new MemoryStream();
        void Str(byte[] b) { var len = BitConverter.GetBytes(b.Length); if (BitConverter.IsLittleEndian) Array.Reverse(len); ms.Write(len); ms.Write(b); }
        static byte[] Mpint(byte[] b) => (b[0] & 0x80) != 0 ? [0, .. b] : b;
        Str(Encoding.ASCII.GetBytes("ssh-rsa")); Str(Mpint(p.Exponent!)); Str(Mpint(p.Modulus!));
        return $"ssh-rsa {Convert.ToBase64String(ms.ToArray())} {comment}";
    }
}
