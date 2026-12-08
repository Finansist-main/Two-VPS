using System.IO.Pipes;
using System.Security.Principal;
using System.Text.Json;
using TwoVps.Core;
using TwoVps.Core.Server;

// labctl status | enable | disable | report | lan true|false | apps <путь>... | wait <состояние> <секунд>
// labctl wizard <vps1> <vps2> <логин> <пароль>   мастер серверов (отпечатки принимаются), затем передача настроек службе
Console.OutputEncoding = System.Text.Encoding.UTF8;
try { return Run(args); }
catch (Exception e) { Console.WriteLine("ОШИБКА: " + e.Message); return 1; }

static int Run(string[] a)
{
    switch (a.FirstOrDefault())
    {
        case "status": return Print(Send(new(IpcCommand.Status)));
        case "enable": return Print(Send(new(IpcCommand.Enable)));
        case "disable": return Print(Send(new(IpcCommand.Disable)));
        case "lan": return Print(Send(new(IpcCommand.SetLan, Flag: bool.Parse(a[1]))));
        case "apps": return Print(Send(new(IpcCommand.SetApps, Apps: a.Skip(1).ToList())));
        case "report":
            var r = Send(new(IpcCommand.Report));
            Console.WriteLine(r.Ok ? r.Text : "ОШИБКА: " + r.Error); return r.Ok ? 0 : 1;
        case "wait":
            var want = Enum.Parse<ProtectionState>(a[1]); var end = DateTime.Now.AddSeconds(int.Parse(a[2])); var t0 = DateTime.Now;
            while (true)
            {
                var s = Send(new(IpcCommand.Status));
                if (s.Status?.State == want) { Console.WriteLine($"{want} через {(int)(DateTime.Now - t0).TotalSeconds} с"); return 0; }
                if (DateTime.Now > end) { Console.Write("не дождались: "); return Print(s) + 1; }
                Thread.Sleep(1000);
            }
        case "wizard":
            ServerLogin L(string host) => new(host, 22, a[3], a[4], null);
            var w = new ServerWizard((name, fp) => { Console.WriteLine($"{name}: отпечаток {fp}"); return true; }, Console.WriteLine);
            var res = w.Run(L(a[1]), L(a[2]), null);
            return Print(Send(new(IpcCommand.Configure, res.Settings, res.Secrets)));
        default: Console.WriteLine("команды: status enable disable report lan apps wait wizard"); return 2;
    }
}

static int Print(IpcResponse r)
{
    var s = r.Status;
    Console.WriteLine($"{(r.Ok ? "OK" : "ОТКАЗ")}|{s?.State}|{s?.Enabled}|{s?.Vps1Ok}|{s?.Vps2Ok}|{r.Error}|{s?.LastError}");
    return r.Ok ? 0 : 1;
}

static IpcResponse Send(IpcRequest req)
{
    using var p = new NamedPipeClientStream(".", Ipc.PipeName, PipeDirection.InOut, PipeOptions.None, TokenImpersonationLevel.Impersonation);
    p.Connect(15000);
    using var w = new StreamWriter(p, leaveOpen: true) { AutoFlush = true };
    using var r = new StreamReader(p, leaveOpen: true);
    w.WriteLine(JsonSerializer.Serialize(req, Ipc.Json));
    return JsonSerializer.Deserialize<IpcResponse>(r.ReadLine() ?? throw new IOException("служба не ответила"), Ipc.Json)!;
}
