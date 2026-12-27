namespace F5.Shared;

/// <summary>Источник цвета периферии. Только G HUB сообщает о приёме команды без чтения цвета.
/// В режиме OpenRGB Direct отсутствие одного цвета означает разные цвета светодиодов.</summary>
public sealed record PeripheralLight(string Source, string? Color, DateTimeOffset? AcceptedAt = null, int? Zones = null)
{
    internal static bool Valid(PeripheralLight? light, bool mouse, DateTimeOffset now)
    {
        if (light == null) return true;
        if (light.Color != null && !OpenRgbCommand.ValidColor(light.Color)) return false;
        return light.Source switch
        {
            "ghub" => mouse && light.Color != null && light.Zones is >= 1 and <= 3 &&
                      light.AcceptedAt > DateTimeOffset.UnixEpoch && light.AcceptedAt <= now.AddMinutes(2),
            "ucal" => !mouse && light.Color != null && light.Zones == null && light.AcceptedAt == null,
            "openrgb" => light.Zones == null && light.AcceptedAt == null,
            _ => false
        };
    }
}
