namespace TwoVps.Service;

/// <summary>Где служба хранит данные. Папку данных закрывает правами установщик: только SYSTEM и администраторы.</summary>
public static class Paths
{
    public static string Data => Environment.GetEnvironmentVariable("TWOVPS_DATA")
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "TwoVps");
    public static string Settings => Path.Combine(Data, "settings.json");
    public static string Secrets => Path.Combine(Data, "secrets.bin");
    public static string SingBoxConfig => Path.Combine(Data, "sing-box.json");
    public static string Logs => Path.Combine(Data, "logs");
    public static string SingBoxLog => Path.Combine(Logs, "sing-box.log");
    public static string SingBoxExe => Path.Combine(AppContext.BaseDirectory, "sing-box.exe");
}
