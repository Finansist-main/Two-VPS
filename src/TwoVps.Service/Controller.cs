using System.Net;
using TwoVps.Core;

namespace TwoVps.Service;

/// <summary>
/// Сердце службы. Каждые 5 секунд: если защита включена, держит фильтры WFP и sing-box, проверяет оба сервера
/// и вычисляет состояние по таблице раздела 2 ТЗ. Фильтры ставятся раньше sing-box и снимаются только по «Отключить».
/// </summary>
public sealed class Controller(Log log, SingBoxHost singBox) : BackgroundService
{
    readonly SemaphoreSlim gate = new(1, 1);
    Settings settings = new();
    Secrets? secrets;
    string? appliedPlan;
    IpcStatus status = MakeStatus(new(), ProtectionState.Off, false, null, null, null);
    public string Version { get; } = typeof(Controller).Assembly.GetName().Version?.ToString(3) ?? "?";

    public IpcStatus Status => status;

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        log.Cleanup();
        await Locked(() =>
        {
            settings = Core.Settings.Load(Paths.Settings);
            secrets = SecretStore.Load(Paths.Secrets);
            UpdateRedactor();
            log.Write($"служба {Version} запущена, защита {(settings.ProtectionEnabled ? "включена" : "выключена")}");
            return Task.CompletedTask;
        });
        while (!ct.IsCancellationRequested)
        {
            await Locked(() => Tick(ct));
            try { await Task.Delay(TimeSpan.FromSeconds(5), ct); } catch (TaskCanceledException) { }
        }
    }

    /// <summary>При остановке службы фильтры остаются: интернет закрыт, пока служба не вернётся (кроме «Отключить»).</summary>
    public override async Task StopAsync(CancellationToken ct)
    {
        await base.StopAsync(ct);
        singBox.Stop();
        log.Write("служба остановлена");
    }

    async Task Tick(CancellationToken ct)
    {
        string? error = null;
        int? d1 = null, d2 = null;
        var ready = false;
        try
        {
            if (!settings.ProtectionEnabled || secrets is null || !settings.IsConfigured)
            {
                if (appliedPlan is not null || Wfp.IsArmed()) { singBox.Stop(); Wfp.Remove(); appliedPlan = null; log.Write("фильтры сняты"); }
            }
            else
            {
                // Перед (пере)запуском sing-box туннель закрывается для всех программ, кроме службы и sing-box.
                EnsureFilters(open: !singBox.NeedsStart(settings, secrets) && singBox.Verified);
                singBox.Ensure(settings, secrets);
                ready = await singBox.ApiReady(ct);
                if (ready && !singBox.Verified)
                {
                    // Без выбранных программ различать нечего: всё идёт в цепочку.
                    singBox.Verified = settings.SelectedApps.Count == 0 || await singBox.ProcessLookupWorks(ct);
                    if (singBox.Verified) { EnsureFilters(open: true); log.Write("sing-box различает программы, туннель открыт"); }
                    else { ready = false; error = "sing-box пока не различает программы, интернет закрыт"; }
                }
                if (ready)
                {
                    var t1 = singBox.Delay("direct", ct); var t2 = singBox.Delay("chain", ct);
                    d1 = await t1; d2 = await t2;
                }
            }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            error = e.Message;
            log.Write("ошибка: " + e.Message);
        }
        var state = Protection.Evaluate(settings.ProtectionEnabled && settings.IsConfigured, ready, d1 is not null, d2 is not null);
        if (state != status.State) log.Write($"состояние: {Protection.Text(state)}");
        status = MakeStatus(settings, state, settings.IsConfigured, d1, d2, error, Version);
    }

    /// <param name="open">Туннель открыт всем программам; иначе только службе и sing-box (до проверки sing-box).</param>
    void EnsureFilters(bool open)
    {
        if (!IPAddress.TryParse(settings.Vps1!.Address, out var ip)) throw new InvalidOperationException("Адрес VPS1 должен быть IP-адресом.");
        var plan = FilterPlan.Build(ip, settings.Vps1.Port, Paths.SingBoxExe, settings.AllowLan,
            open ? null : [Paths.SingBoxExe, Environment.ProcessPath!]);
        var fp = string.Join("|", plan);
        if (fp == appliedPlan && Wfp.IsArmed()) return;
        Wfp.Apply(plan);
        appliedPlan = fp;
        log.Write($"фильтры WFP поставлены: {plan.Count}");
    }

    public async Task<IpcResponse> Handle(IpcRequest r, bool fromInteractiveUser)
    {
        IpcResponse resp = new(true);
        await Locked(async () =>
        {
            switch (r.Command)
            {
                case IpcCommand.Status: break;
                case IpcCommand.Report: resp = new(true, Text: Report()); return;
                case IpcCommand.Enable:
                    if (!settings.IsConfigured || secrets is null) { resp = new(false, "Сначала настройте серверы."); return; }
                    settings.ProtectionEnabled = true; Save(); log.Write("защита включена пользователем"); break;
                case IpcCommand.Disable:
                    if (!fromInteractiveUser) { resp = new(false, "Отключить защиту может только вошедший пользователь."); return; }
                    settings.ProtectionEnabled = false; Save(); log.Write("защита выключена пользователем"); break;
                case IpcCommand.Configure:
                    if (r.Settings is null || r.Secrets is null) { resp = new(false, "Нет настроек."); return; }
                    // Мастер меняет только данные серверов; список программ и прочие настройки остаются.
                    settings.Vps1 = r.Settings.Vps1; settings.Vps1Ssh = r.Settings.Vps1Ssh; settings.Vps2Ssh = r.Settings.Vps2Ssh;
                    secrets = r.Secrets;
                    SecretStore.Save(Paths.Secrets, secrets); Save(); UpdateRedactor();
                    log.Write("настройки серверов сохранены"); break;
                case IpcCommand.SetApps:
                    settings.SelectedApps = (r.Apps ?? []).Select(Core.Settings.NormalizePath).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                    Save(); log.Write($"выбранных программ: {settings.SelectedApps.Count}"); break;
                case IpcCommand.SetLan:
                    settings.AllowLan = r.Flag ?? true; Save(); log.Write($"локальная сеть: {(settings.AllowLan ? "доступна" : "закрыта")}"); break;
            }
            await Tick(CancellationToken.None);
            resp = resp with { Status = status };
        });
        return resp;
    }

    string Report() =>
        $"""
        Two-VPS {Version}, отчёт {DateTime.Now:yyyy-MM-dd HH:mm:ss}
        Windows: {Environment.OSVersion.VersionString}
        Состояние: {Protection.Text(status.State)}; VPS1 {(status.Vps1Ok ? "работает" : "не отвечает")}, VPS2 {(status.Vps2Ok ? "работает" : "не отвечает")}
        Последняя ошибка: {status.LastError ?? "нет"}
        Выбранных программ: {settings.SelectedApps.Count}; локальная сеть: {(settings.AllowLan ? "доступна" : "закрыта")}
        Фильтры WFP стоят: {Wfp.IsArmed()}

        {log.LastDay()}
        """;

    void Save() => settings.Save(Paths.Settings);

    void UpdateRedactor()
    {
        var hide = new List<string>();
        if (secrets is not null) hide.AddRange([secrets.DirectUserId, secrets.ChainUserId]);
        if (settings.Vps1 is not null) hide.AddRange([settings.Vps1.Address, settings.Vps1.PublicKey, settings.Vps1.ShortId]);
        if (settings.Vps1Ssh is not null) hide.Add(settings.Vps1Ssh.Host);
        if (settings.Vps2Ssh is not null) hide.Add(settings.Vps2Ssh.Host);
        log.Redactor = new Redactor(hide);
    }

    async Task Locked(Func<Task> run)
    {
        await gate.WaitAsync();
        try { await run(); } finally { gate.Release(); }
    }

    static IpcStatus MakeStatus(Settings s, ProtectionState st, bool configured, int? d1, int? d2, string? err, string version = "") =>
        new(st, Protection.Text(st), configured, s.ProtectionEnabled, d1 is not null, d2 is not null, d1, d2, err,
            [.. s.SelectedApps], s.AllowLan, version);
}
