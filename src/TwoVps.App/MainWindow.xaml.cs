using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using TwoVps.Core;
using TwoVps.Core.Server;

namespace TwoVps.App;

public partial class MainWindow : Window
{
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(3) };
    readonly Tray tray;
    IpcStatus? last;
    bool wizardShown, reallyClose;

    public MainWindow()
    {
        InitializeComponent();
        tray = new Tray(ShowFromTray, () => { reallyClose = true; Close(); });
        timer.Tick += async (_, _) => await Refresh();
        timer.Start();
        AutostartBox.IsChecked = Autostart.Enabled;
        Loaded += async (_, _) => await Refresh();
        // Крестик прячет окно в значок у часов; защиту держит служба, окно для неё не нужно.
        Closing += (_, e) => { if (!reallyClose) { e.Cancel = true; Hide(); } };
        Closed += (_, _) => tray.Dispose();
    }

    void ShowFromTray() { Show(); WindowState = WindowState.Normal; Activate(); }

    async Task Refresh(IpcResponse? r = null)
    {
        r ??= await ServiceClient.Send(new(IpcCommand.Status));
        if (!r.Ok || r.Status is null)
        {
            StateText.Text = "Нет связи со службой";
            ErrorText.Text = r.Error ?? "";
            StateBox.Background = Brush("#EEE");
            tray.Update("gray", "Two-VPS: нет связи со службой");
            return;
        }
        var s = r.Status;
        if (last is not null && last.State != s.State) tray.Notify(s.Text);
        last = s;
        StateText.Text = s.Configured ? s.Text : "Серверы не настроены";
        StateBox.Background = Brush(Protection.Color(s.State) switch { "green" => "#DFF5E1", "yellow" => "#FFF4CC", "red" => "#FADBD8", _ => "#EEE" });
        ToggleButton.Content = s.Enabled ? "Отключить защиту" : "Включить защиту";
        ToggleButton.IsEnabled = s.Configured;
        Dot(Vps1Dot, Vps1Text, s.Enabled, s.Vps1Ok, s.Vps1DelayMs, "VPS1");
        Dot(Vps2Dot, Vps2Text, s.Enabled, s.Vps2Ok, s.Vps2DelayMs, "VPS2 (через VPS1)");
        ErrorText.Text = s.LastError ?? r.Error ?? "";
        LanBox.IsChecked = s.AllowLan;
        if (!AppsList.Items.Cast<string>().SequenceEqual(s.Apps))
        { AppsList.Items.Clear(); foreach (var a in s.Apps) AppsList.Items.Add(a); }
        VersionText.Text = $"Версия службы {s.Version}, окна {typeof(MainWindow).Assembly.GetName().Version?.ToString(3)}";
        tray.Update(Protection.Color(s.State), "Two-VPS: " + s.Text);
        // Первый запуск: сразу открываем мастер серверов.
        if (!s.Configured && !wizardShown && IsVisible) { wizardShown = true; Tabs.SelectedIndex = 2; }
    }

    static void Dot(System.Windows.Shapes.Ellipse dot, System.Windows.Controls.TextBlock text, bool enabled, bool ok, int? ms, string name)
    {
        dot.Fill = Brush(!enabled ? "#BBB" : ok ? "#2E9E44" : "#D33");
        text.Text = !enabled ? $"{name}: защита выключена" : ok ? $"{name}: работает, {ms} мс" : $"{name}: не отвечает";
    }

    static SolidColorBrush Brush(string hex) => new((Color)ColorConverter.ConvertFromString(hex));

    async void Toggle_Click(object sender, RoutedEventArgs e)
    {
        var off = last?.Enabled == true;
        if (off && MessageBox.Show(this, "Отключить защиту? Интернет пойдёт напрямую, мимо ваших серверов.", "Two-VPS",
                MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        ToggleButton.IsEnabled = false;
        await Refresh(await ServiceClient.Send(new(off ? IpcCommand.Disable : IpcCommand.Enable)));
    }

    async Task SendApps(IEnumerable<string> apps) => await Refresh(await ServiceClient.Send(new(IpcCommand.SetApps, Apps: apps.ToList())));
    IEnumerable<string> CurrentApps => AppsList.Items.Cast<string>();

    async void Browse_Click(object sender, RoutedEventArgs e)
    {
        var d = new OpenFileDialog { Filter = "Программы (*.exe)|*.exe", Multiselect = true, Title = "Выберите программы, которые пойдут через VPS1" };
        if (d.ShowDialog(this) == true) await SendApps(CurrentApps.Concat(d.FileNames));
    }

    void Running_Opened(object? sender, EventArgs e)
    {
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var paths = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in Process.GetProcesses())
        {
            try { if (p.MainModule?.FileName is { } f && !f.StartsWith(windows, StringComparison.OrdinalIgnoreCase)) paths.Add(f); }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { }
            finally { p.Dispose(); }
        }
        RunningBox.ItemsSource = paths.ToList();
    }

    async void AddRunning_Click(object sender, RoutedEventArgs e)
    {
        if (RunningBox.SelectedItem is string p) await SendApps(CurrentApps.Append(p));
    }

    async void Remove_Click(object sender, RoutedEventArgs e)
    {
        var drop = AppsList.SelectedItems.Cast<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (drop.Count > 0) await SendApps(CurrentApps.Where(a => !drop.Contains(a)));
    }

    async void Lan_Click(object sender, RoutedEventArgs e) =>
        await Refresh(await ServiceClient.Send(new(IpcCommand.SetLan, Flag: LanBox.IsChecked == true)));

    void Autostart_Click(object sender, RoutedEventArgs e) => Autostart.Enabled = AutostartBox.IsChecked == true;

    async void Report_Click(object sender, RoutedEventArgs e)
    {
        var r = await ServiceClient.Send(new(IpcCommand.Report), 30000);
        if (!r.Ok) { MessageBox.Show(this, r.Error, "Two-VPS", MessageBoxButton.OK, MessageBoxImage.Error); return; }
        var d = new SaveFileDialog { FileName = $"two-vps-отчёт-{DateTime.Now:yyyyMMdd-HHmm}.txt", Filter = "Текст (*.txt)|*.txt" };
        if (d.ShowDialog(this) == true) File.WriteAllText(d.FileName, r.Text);
    }

    void V1Key_Click(object sender, RoutedEventArgs e) => PickKey(V1Key);
    void V2Key_Click(object sender, RoutedEventArgs e) => PickKey(V2Key);
    void PickKey(System.Windows.Controls.TextBox box)
    {
        var d = new OpenFileDialog { Title = "Закрытый ключ SSH" };
        if (d.ShowDialog(this) == true) box.Text = d.FileName;
    }

    async void Setup_Click(object sender, RoutedEventArgs e)
    {
        if (!int.TryParse(V1Port.Text, out var p1) || !int.TryParse(V2Port.Text, out var p2) || V1Host.Text.Trim() == "" || V2Host.Text.Trim() == "")
        { SetupLog.Text = "Заполните адреса и порты обоих серверов."; return; }
        var vps1 = new ServerLogin(V1Host.Text.Trim(), p1, V1User.Text.Trim(), V1Pass.Password, V1Key.Text.Trim());
        var vps2 = new ServerLogin(V2Host.Text.Trim(), p2, V2User.Text.Trim(), V2Pass.Password, V2Key.Text.Trim());
        SetupButton.IsEnabled = false; SetupLog.Text = "";
        void Log(string t) => Dispatcher.Invoke(() => { SetupLog.AppendText($"{DateTime.Now:HH:mm:ss} {t}\n"); SetupLog.ScrollToEnd(); });
        bool Confirm(string name, string fp) => Dispatcher.Invoke(() => MessageBox.Show(this,
            $"{name}: отпечаток ключа сервера\n\n{fp}\n\nЕсли он совпадает с отпечатком в панели хостинга (или это ваш новый сервер), нажмите «Да». Дальше отпечаток проверяется при каждом входе.",
            "Проверка сервера", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes);
        try
        {
            var result = await Task.Run(() => new ServerWizard(Confirm, Log).Run(vps1, vps2, null));
            var r = await ServiceClient.Send(new(IpcCommand.Configure, result.Settings, result.Secrets), 30000);
            Log(r.Ok ? "Настройки переданы службе. Включите защиту на вкладке «Главная»." : "Служба не приняла настройки: " + r.Error);
            if (r.Ok) { V1Pass.Clear(); V2Pass.Clear(); await Refresh(r); }
        }
        catch (Exception ex) { Log("Ошибка: " + ex.Message); }
        finally { SetupButton.IsEnabled = true; }
    }
}
