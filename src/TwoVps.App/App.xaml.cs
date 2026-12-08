using System.Windows;

namespace TwoVps.App;

/// <summary>Одна копия окна на пользователя. С ключом --tray (автозапуск) окно не показывается, только значок у часов.</summary>
public partial class App : Application
{
    Mutex? single;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        single = new Mutex(true, @"Local\TwoVps.App", out var first);
        if (!first) { Shutdown(); return; }
        var w = new MainWindow();
        MainWindow = w;
        if (!e.Args.Contains("--tray")) w.Show();
    }

    protected override void OnExit(ExitEventArgs e) { single?.Dispose(); base.OnExit(e); }
}
