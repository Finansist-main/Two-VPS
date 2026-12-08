using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using TwoVps.Core;

namespace TwoVps.Service;

/// <summary>Запуск sing-box и проверка серверов через его локальный интерфейс (замер задержки до сайта через нужный выход).</summary>
public sealed class SingBoxHost(Log log) : IDisposable
{
    Process? proc;
    string? runningConfig;
    int port;
    string secret = "";
    readonly HttpClient http = new() { Timeout = TimeSpan.FromSeconds(8) };

    public bool Running => proc is { HasExited: false };

    /// <summary>Этот запуск sing-box прошёл проверку: различает программы. Сбрасывается при каждом запуске.</summary>
    public bool Verified { get; set; }

    /// <summary>Нужно ли (пере)запустить sing-box: процесса нет, он умер или настройки изменились.</summary>
    public bool NeedsStart(Settings s, Secrets k) => !(Running && runningConfig is not null && SameInputs(s, k));

    /// <summary>Запускает sing-box с этими настройками или перезапускает, если настройки изменились или процесс умер.</summary>
    public void Ensure(Settings s, Secrets k)
    {
        if (!NeedsStart(s, k)) return;
        Stop();
        Verified = false;
        KillStrays();
        port = FreePort();
        secret = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        var json = SingBoxConfig.Client(s, k, Paths.SingBoxLog, port, secret);
        Directory.CreateDirectory(Paths.Data);
        File.WriteAllText(Paths.SingBoxConfig, json);
        var psi = new ProcessStartInfo(Paths.SingBoxExe, $"run -c \"{Paths.SingBoxConfig}\" -D \"{Paths.Data}\"")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true,
        };
        proc = Process.Start(psi) ?? throw new InvalidOperationException("sing-box не запустился.");
        proc.ErrorDataReceived += (_, e) => { if (e.Data is not null) log.Write("sing-box: " + e.Data); };
        proc.OutputDataReceived += (_, e) => { if (e.Data is not null) log.Write("sing-box: " + e.Data); };
        proc.BeginErrorReadLine(); proc.BeginOutputReadLine();
        runningConfig = Fingerprint(s, k);
        log.Write($"sing-box запущен, процесс {proc.Id}");
    }

    public void Stop()
    {
        if (proc is null) return;
        try { if (!proc.HasExited) { proc.Kill(entireProcessTree: true); proc.WaitForExit(5000); } } catch (InvalidOperationException) { }
        proc.Dispose(); proc = null; runningConfig = null;
        log.Write("sing-box остановлен");
    }

    /// <summary>Если служба упала, её sing-box остался жить: второй экземпляр не поднимет туннель с тем же именем.</summary>
    static void KillStrays()
    {
        foreach (var p in Process.GetProcessesByName("sing-box"))
            using (p)
                try { if (string.Equals(p.MainModule?.FileName, Paths.SingBoxExe, StringComparison.OrdinalIgnoreCase)) { p.Kill(); p.WaitForExit(5000); } }
                catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { }
    }

    /// <summary>Отвечает ли локальный интерфейс sing-box (процесс поднялся и принял настройки).</summary>
    public async Task<bool> ApiReady(CancellationToken ct)
    {
        if (!Running) return false;
        try { using var r = await Get("/version", ct); return r.IsSuccessStatusCode; }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { return false; }
    }

    /// <summary>
    /// Задержка до проверочного сайта через выход «direct» (VPS1) или «chain» (VPS1, затем VPS2). null: нет связи.
    /// Сайт выбирает сам sing-box (https://www.gstatic.com/generate_204): адрес в запросе версия 1.14 не учитывает.
    /// </summary>
    public async Task<int?> Delay(string outbound, CancellationToken ct)
    {
        if (!Running) return null;
        try
        {
            using var r = await Get($"/proxies/{outbound}/delay?timeout=5000", ct);
            if (!r.IsSuccessStatusCode) return null;
            var d = JsonNode.Parse(await r.Content.ReadAsStringAsync(ct))?["delay"];
            return d is null ? null : (int)d;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException) { return null; }
    }

    /// <summary>
    /// Различает ли sing-box программы. Первые секунды после запуска он их не узнаёт и отправляет всё в цепочку,
    /// то есть выбранная программа вышла бы с адресом VPS2. Служба открывает своё соединение через туннель
    /// и ищет его в списке соединений sing-box: указан ли путь к службе. До 10 секунд попыток.
    /// </summary>
    public async Task<bool> ProcessLookupWorks(CancellationToken ct)
    {
        var me = Environment.ProcessPath;
        if (!Running || me is null) return false;
        var end = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < end)
        {
            using var c = new TcpClient();
            try
            {
                using var t = CancellationTokenSource.CreateLinkedTokenSource(ct);
                t.CancelAfter(2000);
                await c.ConnectAsync(IPAddress.Parse(SingBoxConfig.PublicDns), 443, t.Token);
                var port = ((IPEndPoint)c.Client.LocalEndPoint!).Port.ToString();
                for (var i = 0; i < 10; i++)
                {
                    using var r = await Get("/connections", ct);
                    var list = JsonNode.Parse(await r.Content.ReadAsStringAsync(ct))?["connections"]?.AsArray() ?? new JsonArray();
                    var mine = list.FirstOrDefault(x => x?["metadata"]?["sourcePort"]?.ToString() == port);
                    if (mine is not null)
                    {
                        var path = mine["metadata"]?["processPath"]?.ToString();
                        if (string.Equals(path, me, StringComparison.OrdinalIgnoreCase)) return true;
                        break;  // соединение есть, но программа не узнана: новое соединение
                    }
                    await Task.Delay(100, ct);
                }
            }
            catch (Exception e) when (!ct.IsCancellationRequested && e is SocketException or OperationCanceledException
                or HttpRequestException or System.Text.Json.JsonException or InvalidOperationException) { }
            await Task.Delay(300, ct);
        }
        return false;
    }

    Task<HttpResponseMessage> Get(string path, CancellationToken ct)
    {
        var req = new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:{port}{path}");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", secret);
        return http.SendAsync(req, ct);
    }

    bool SameInputs(Settings s, Secrets k) => runningConfig == Fingerprint(s, k);

    static string Fingerprint(Settings s, Secrets k) =>
        Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(
            SingBoxConfig.Client(s, k, Paths.SingBoxLog, 1, "x"))));

    static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start(); var p = ((IPEndPoint)l.LocalEndpoint).Port; l.Stop();
        return p;
    }

    public void Dispose() { Stop(); http.Dispose(); }
}
