namespace TwoVps.Core;

public enum ProtectionState
{
    Off,           // пользователь выключил защиту: обычная сеть
    Recovering,    // служба запускает sing-box или проверяет готовность: всё закрыто
    Protected,     // оба сервера работают
    Vps2Down,      // обычные программы закрыты, выбранные через VPS1
    Vps1Down,      // всё закрыто
}

/// <summary>Таблица раздела 2 ТЗ: из наблюдений службы в состояние и строку для пользователя.</summary>
public static class Protection
{
    /// <param name="enabled">Пользователь включил защиту.</param>
    /// <param name="ready">sing-box запущен и прошёл проверку готовности.</param>
    /// <param name="vps1">Проверка через пользователя «direct» прошла.</param>
    /// <param name="vps2">Проверка через пользователя «chain» прошла.</param>
    public static ProtectionState Evaluate(bool enabled, bool ready, bool vps1, bool vps2) =>
        !enabled ? ProtectionState.Off
        : !ready ? ProtectionState.Recovering
        : !vps1 ? ProtectionState.Vps1Down
        : !vps2 ? ProtectionState.Vps2Down
        : ProtectionState.Protected;

    public static string Text(ProtectionState s) => s switch
    {
        ProtectionState.Off => "Защита выключена",
        ProtectionState.Recovering => "Защита восстанавливается",
        ProtectionState.Protected => "Защищено",
        ProtectionState.Vps2Down => "VPS2 недоступен, обычный трафик закрыт",
        ProtectionState.Vps1Down => "VPS1 недоступен, интернет закрыт",
        _ => s.ToString(),
    };

    /// <summary>Цвет значка у часов: зелёный, жёлтый, красный, серый.</summary>
    public static string Color(ProtectionState s) => s switch
    {
        ProtectionState.Protected => "green",
        ProtectionState.Vps2Down => "yellow",
        ProtectionState.Off => "gray",
        _ => "red",
    };

    /// <summary>Фильтры WFP стоят во всех состояниях, кроме «выключено».</summary>
    public static bool FiltersRequired(ProtectionState s) => s != ProtectionState.Off;
}
