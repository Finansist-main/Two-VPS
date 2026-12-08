using System.Text.Json;
using System.Text.Json.Serialization;

namespace TwoVps.Core;

/// <summary>Доступ к серверу по SSH. Пароль не хранится: мастер ставит свой ключ и дальше входит по нему.</summary>
public sealed record SshAccess(string Host, int Port, string User, string? HostKeySha256);

/// <summary>Параметры туннеля VLESS + Reality к одному серверу.</summary>
public sealed record TunnelEndpoint(
    string Address,      // адрес сервера, к которому подключаются (для VPS2 его знает только VPS1)
    int Port,            // порт туннеля, по умолчанию 443
    string ServerName,   // сайт-маскировка Reality (SNI)
    string PublicKey,    // открытый ключ Reality
    string ShortId);

/// <summary>Всё, что знает компьютер. Секреты (идентификаторы пользователей, ключ SSH) лежат отдельно, см. SecretStore.</summary>
public sealed class Settings
{
    public const int CurrentVersion = 1;
    public int Version { get; set; } = CurrentVersion;

    public SshAccess? Vps1Ssh { get; set; }
    public SshAccess? Vps2Ssh { get; set; }      // вход на VPS2 только через VPS1
    public TunnelEndpoint? Vps1 { get; set; }     // адрес VPS2 на компьютере не нужен для туннеля, только для SSH через VPS1

    /// <summary>Полные пути выбранных программ: они выходят через VPS1.</summary>
    public List<string> SelectedApps { get; set; } = [];

    /// <summary>Локальная сеть (принтер, роутер) доступна. DNS в локальную сеть закрыт всегда.</summary>
    public bool AllowLan { get; set; } = true;

    /// <summary>Пользователь включил защиту. Служба восстанавливает это состояние после перезагрузки.</summary>
    public bool ProtectionEnabled { get; set; }

    public bool IsConfigured => Vps1 is not null && Vps1Ssh is not null && Vps2Ssh is not null;

    static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    public static Settings FromJson(string json)
    {
        var s = JsonSerializer.Deserialize<Settings>(json, Json) ?? new Settings();
        if (s.Version > CurrentVersion)
            throw new InvalidDataException($"Настройки от более новой версии программы ({s.Version}).");
        s.SelectedApps = s.SelectedApps.Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(NormalizePath).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return s;
    }

    public static Settings Load(string path) => File.Exists(path) ? FromJson(File.ReadAllText(path)) : new Settings();

    /// <summary>Запись через временный файл: при сбое старые настройки остаются целыми.</summary>
    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, ToJson());
        File.Move(tmp, path, overwrite: true);
    }

    public static string NormalizePath(string path) => Path.GetFullPath(path.Trim().Trim('"'));
}

/// <summary>Секреты: идентификаторы двух пользователей VPS1 и закрытый ключ SSH.</summary>
public sealed record Secrets(string DirectUserId, string ChainUserId, string SshPrivateKey);
