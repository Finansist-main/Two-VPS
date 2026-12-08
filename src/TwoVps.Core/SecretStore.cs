using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace TwoVps.Core;

/// <summary>
/// Секреты шифруются DPAPI на уровне компьютера и лежат в папке, закрытой правами для всех, кроме службы и администраторов
/// (права ставит установщик). Дополнительная энтропия не даёт расшифровать файл чужой программе, просто вызвав DPAPI.
/// </summary>
public static class SecretStore
{
    static readonly byte[] Entropy = Encoding.UTF8.GetBytes("TwoVps.v2.secrets");

    public static byte[] Protect(Secrets s) =>
        ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(s), Entropy, DataProtectionScope.LocalMachine);

    public static Secrets Unprotect(byte[] data) =>
        JsonSerializer.Deserialize<Secrets>(ProtectedData.Unprotect(data, Entropy, DataProtectionScope.LocalMachine))
        ?? throw new InvalidDataException("Файл секретов пуст.");

    public static void Save(string path, Secrets s)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".tmp";
        File.WriteAllBytes(tmp, Protect(s));
        File.Move(tmp, path, overwrite: true);
    }

    public static Secrets? Load(string path) => File.Exists(path) ? Unprotect(File.ReadAllBytes(path)) : null;
}
