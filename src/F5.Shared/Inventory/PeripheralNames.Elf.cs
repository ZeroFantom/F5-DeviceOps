using System.Security.Cryptography;
using System.Text;

namespace F5.Shared;

public static partial class PeripheralNames
{
    // USB 258A:0049 is not an exclusive model identifier. No UCAL feature requests on these devices.
    /// <summary>Модель ELF, которую подтверждает USB-дескриптор клавиатуры.</summary>
    public const string ElfModel = "Redragon ELF · K649-RGB";
    /// <summary>Общий идентификатор семейства, требующий сверки наклейки перед установкой ПО.</summary>
    public const string ElfCandidate = "Gaming Keyboard · USB 258A:0049 · проверить ELF K649";

    const string ElfInterface = @"HID\VID_258A&PID_0049&MI_00\";

    static bool ValidElfInterface(string? instance) =>
        instance is { Length: <= 512 } && instance.Length > ElfInterface.Length &&
        instance.StartsWith(ElfInterface, StringComparison.OrdinalIgnoreCase) &&
        instance[ElfInterface.Length..].All(c => char.IsAsciiLetterOrDigit(c) || c is '&' or '_' or '-' or '.');

    /// <summary>Привязывает согласие на установку ELF к наблюдаемому интерфейсу и контейнеру Windows на этом ПК.</summary>
    /// <remarks>Сырые идентификаторы остаются на станции. Отпечаток не является серийным номером устройства.</remarks>
    public static string? ElfStamp(string? instance, Guid? container)
    {
        if (!ValidElfInterface(instance) || container is not { } id || id == Guid.Empty ||
            id == new Guid("00000000-0000-0000-ffff-ffffffffffff")) return null;
        string key = $"{Environment.MachineName.ToUpperInvariant()}|{instance!.ToUpperInvariant()}|{id:D}";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
    }

    /// <summary>Сопоставляет основную клавиатуру с поддерживаемым пакетом без изменения состояния HID.</summary>
    public static string? RedragonSoftware(string instance)
    {
        if (KeyboardId(instance) != "258A:0049") return UcalModel(instance, true);
        if (!OperatingSystem.IsWindows()) return null;
        return ElfIdentity(instance, HidModel(instance, "258A:0049", out _));
    }

    static string? ElfIdentity(string instance, string? product)
    {
        if (!ValidElfInterface(instance)) return null;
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
        var container = Guid.NewGuid();
        var stamp = ElfStamp(main, container);
        if (stamp is not { Length: 64 } || !stamp.All(char.IsAsciiHexDigitUpper) ||
            stamp != ElfStamp(main.ToLowerInvariant(), container) || stamp == ElfStamp(main + "2", container) ||
            stamp == ElfStamp(main, Guid.NewGuid()) || ElfStamp(main, null) != null || ElfStamp(main, Guid.Empty) != null ||
            ElfStamp(main, new Guid("00000000-0000-0000-ffff-ffffffffffff")) != null ||
            new[] { null, ElfInterface, main + @"\B", main + "\n", main.Replace("MI_00", "MI_01"), main.Replace("0049", "010C") }
                .Any(value => ElfStamp(value, container) != null))
            throw new InvalidOperationException("ELF consent identity");
    }
}
