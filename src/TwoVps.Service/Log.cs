using TwoVps.Core;

namespace TwoVps.Service;

/// <summary>Журнал службы: файл на каждый день, хранится двое суток, секреты скрываются до записи.</summary>
public sealed class Log
{
    readonly object gate = new();
    public Redactor Redactor { get; set; } = new([]);

    public void Write(string text)
    {
        var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {Redactor.Clean(text)}";
        lock (gate)
        {
            Directory.CreateDirectory(Paths.Logs);
            File.AppendAllText(Path.Combine(Paths.Logs, $"service-{DateTime.Now:yyyyMMdd}.log"), line + Environment.NewLine);
        }
    }

    public void Cleanup()
    {
        if (!Directory.Exists(Paths.Logs)) return;
        foreach (var f in Directory.GetFiles(Paths.Logs, "service-*.log"))
            if (File.GetLastWriteTime(f) < DateTime.Now.AddDays(-2)) File.Delete(f);
        if (File.Exists(Paths.SingBoxLog) && new FileInfo(Paths.SingBoxLog).Length > 20 << 20)
            File.Move(Paths.SingBoxLog, Paths.SingBoxLog + ".old", overwrite: true);
    }

    /// <summary>Журнал за последние сутки для отчёта.</summary>
    public string LastDay()
    {
        if (!Directory.Exists(Paths.Logs)) return "";
        var since = DateTime.Now.AddDays(-1);
        var parts = Directory.GetFiles(Paths.Logs, "service-*.log").Order()
            .Where(f => File.GetLastWriteTime(f) >= since).Select(File.ReadAllText);
        var sb = string.Join("", parts);
        if (File.Exists(Paths.SingBoxLog))
        {
            using var fs = new FileStream(Paths.SingBoxLog, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            fs.Seek(Math.Max(0, fs.Length - (512 << 10)), SeekOrigin.Begin);
            sb += "\n--- sing-box (конец журнала) ---\n" + new StreamReader(fs).ReadToEnd();
        }
        return Redactor.Clean(sb);
    }
}
