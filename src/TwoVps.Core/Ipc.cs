using System.Text.Json;
using System.Text.Json.Serialization;

namespace TwoVps.Core;

/// <summary>Обмен окна и службы через именованный канал: одна строка JSON запроса, одна строка ответа.</summary>
public static class Ipc
{
    public const string PipeName = "TwoVps.v2";

    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() },
    };
}

public enum IpcCommand
{
    Status,        // состояние
    Enable,        // включить защиту
    Disable,       // выключить защиту (только от вошедшего пользователя)
    Configure,     // сохранить настройки серверов и секреты после мастера
    SetApps,       // новый список выбранных программ
    SetLan,        // доступ к локальной сети
    Report,        // отчёт для диагностики (секреты скрыты)
}

public sealed record IpcRequest(IpcCommand Command, Settings? Settings = null, Secrets? Secrets = null, List<string>? Apps = null, bool? Flag = null);

public sealed record IpcStatus(
    ProtectionState State, string Text, bool Configured, bool Enabled,
    bool Vps1Ok, bool Vps2Ok, int? Vps1DelayMs, int? Vps2DelayMs,
    string? LastError, List<string> Apps, bool AllowLan, string Version);

public sealed record IpcResponse(bool Ok, string? Error = null, IpcStatus? Status = null, string? Text = null);
