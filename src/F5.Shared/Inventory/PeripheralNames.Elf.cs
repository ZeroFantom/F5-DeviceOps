namespace F5.Shared;

public static partial class PeripheralNames
{
    // USB 258A:0049 is not an exclusive model identifier. No UCAL feature requests on these devices.
    /// <summary>Модель ELF, которую подтверждает USB-дескриптор клавиатуры.</summary>
    public const string ElfModel = "Redragon ELF · K649-RGB";
    /// <summary>Общий идентификатор семейства, требующий сверки наклейки перед установкой ПО.</summary>
    public const string ElfCandidate = "Gaming Keyboard · USB 258A:0049 · проверить ELF K649";

    /// <summary>Сопоставляет основную клавиатуру с поддерживаемым пакетом без изменения состояния HID.</summary>
    public static string? RedragonSoftware(string instance)
    {
        if (KeyboardId(instance) != "258A:0049") return UcalModel(instance, true);
        if (!OperatingSystem.IsWindows()) return null;
        return ElfIdentity(instance, HidModel(instance, "258A:0049", out _));
    }

    static string? ElfIdentity(string instance, string? product)
    {
        if (!instance.StartsWith(@"HID\VID_258A&PID_0049&MI_00\", StringComparison.OrdinalIgnoreCase)) return null;
        return product?.Trim().ToUpperInvariant() switch
        {
            "REDRAGON K649-RGB" or "REDRAGON K649PY-RGB" or "K649-RGB" or "K649PY-RGB" => ElfModel,
            "GAMING KEYBOARD" => ElfCandidate,
            _ => null
        };
    }

    internal static void ElfTest()
    {
        const string main = @"HID\VID_258A&PID_0049&MI_00\A";
        if (ElfIdentity(main, "Gaming Keyboard") != ElfCandidate ||
            ElfIdentity(main, "K649PY-RGB") != ElfModel ||
            ElfIdentity(main, "K649 PRO") != null || ElfIdentity(main, null) != null ||
            ElfIdentity(main.Replace("MI_00", "MI_01"), "Gaming Keyboard") != null ||
            ElfIdentity(main.Replace("0049", "010C"), "Gaming Keyboard") != null)
            throw new InvalidOperationException("ELF device selection");
    }
}
