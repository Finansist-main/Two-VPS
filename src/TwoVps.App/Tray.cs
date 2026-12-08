using System.Drawing;
using System.Runtime.InteropServices;
using Forms = System.Windows.Forms;

namespace TwoVps.App;

/// <summary>Значок у часов: зелёный (защищено), жёлтый (только VPS1), красный (интернет закрыт), серый (выключено).</summary>
public sealed class Tray : IDisposable
{
    readonly Forms.NotifyIcon icon;
    readonly Dictionary<string, Icon> icons = [];
    string color = "";

    public Tray(Action show, Action exit)
    {
        icon = new Forms.NotifyIcon { Visible = true, Text = "Two-VPS" };
        icon.DoubleClick += (_, _) => show();
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Открыть", null, (_, _) => show());
        menu.Items.Add("Закрыть окно (защита остаётся)", null, (_, _) => exit());
        icon.ContextMenuStrip = menu;
        Update("gray", "Two-VPS");
    }

    public void Update(string newColor, string text)
    {
        icon.Text = text.Length > 63 ? text[..63] : text;
        if (newColor == color) return;
        color = newColor;
        icon.Icon = icons.TryGetValue(newColor, out var i) ? i : icons[newColor] = Make(newColor);
    }

    public void Notify(string text) => icon.ShowBalloonTip(4000, "Two-VPS", text, Forms.ToolTipIcon.Info);

    static Icon Make(string name)
    {
        var c = name switch { "green" => Color.FromArgb(46, 158, 68), "yellow" => Color.FromArgb(230, 180, 0), "red" => Color.FromArgb(211, 51, 51), _ => Color.Gray };
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using var b = new SolidBrush(c);
            g.FillEllipse(b, 3, 3, 26, 26);
        }
        var h = bmp.GetHicon();
        var icon = (Icon)Icon.FromHandle(h).Clone();
        DestroyIcon(h);
        return icon;
    }

    [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr h);

    public void Dispose()
    {
        icon.Visible = false; icon.Dispose();
        foreach (var i in icons.Values) i.Dispose();
    }
}

/// <summary>Показ значка после входа в Windows: запись в автозапуске текущего пользователя.</summary>
public static class Autostart
{
    const string Key = @"Software\Microsoft\Windows\CurrentVersion\Run", Name = "TwoVps";
    public static bool Enabled
    {
        get { using var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(Key); return k?.GetValue(Name) is not null; }
        set
        {
            using var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(Key);
            if (value) k.SetValue(Name, $"\"{Environment.ProcessPath}\" --tray"); else k.DeleteValue(Name, false);
        }
    }
}
