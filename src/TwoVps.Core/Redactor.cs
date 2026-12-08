using System.Text.RegularExpressions;

namespace TwoVps.Core;

/// <summary>Скрывает секреты и адреса серверов в журналах и отчёте диагностики.</summary>
public sealed partial class Redactor(IEnumerable<string> secrets)
{
    readonly string[] secrets = secrets.Where(s => !string.IsNullOrEmpty(s) && s.Length >= 4)
        .Distinct().OrderByDescending(s => s.Length).ToArray();

    public string Clean(string text)
    {
        foreach (var s in secrets) text = text.Replace(s, "***", StringComparison.OrdinalIgnoreCase);
        text = Uuid().Replace(text, "***");
        text = PrivateKeyBlock().Replace(text, "*** закрытый ключ ***");
        text = Secret().Replace(text, m => m.Groups[1].Value + "***");
        return text;
    }

    [GeneratedRegex(@"[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}", RegexOptions.IgnoreCase)]
    private static partial Regex Uuid();

    [GeneratedRegex(@"-----BEGIN [A-Z ]*PRIVATE KEY-----.*?-----END [A-Z ]*PRIVATE KEY-----", RegexOptions.Singleline)]
    private static partial Regex PrivateKeyBlock();

    [GeneratedRegex(@"(""(?:private_key|password|secret|uuid|short_id)""\s*:\s*)""[^""]*""", RegexOptions.IgnoreCase)]
    private static partial Regex Secret();
}
