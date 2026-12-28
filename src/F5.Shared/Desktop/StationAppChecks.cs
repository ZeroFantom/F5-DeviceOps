using Id = F5.Shared.DeviceOpsDefaults.Commands;
namespace F5.Shared;

/// <summary>Проверки приложений без запуска. От агента принимаются только коды фиксированной формы для конкретного задания.</summary>
public static class StationAppChecks
{
    /// <summary>Закрытый перечень проверок в каталоге команд администратора.</summary>
    public static IEnumerable<string> Kinds => [Id.AppCheckGta6, Id.AppCheckGtaSession, Id.AppCheckTlauncher,
        Id.AppCheckInstallation, Id.AppCheckProfile];

    /// <summary>Для проверок требуются совместимые версии панели, агента и службы.</summary>
    public static bool Includes(string? kind) => kind is Id.AppCheckGta6 or Id.AppCheckGtaSession or
        Id.AppCheckTlauncher or Id.AppCheckInstallation or Id.AppCheckProfile;

    /// <summary>Результат осмотра не означает, что приложение было запущено или подключилось к серверу.</summary>
    public static string? Explain(string? kind, string? code)
    {
        if (code is not { Length: > 0 and <= 64 }) return null;
        if (kind == Id.AppCheckTlauncher)
            return TLauncherMaintenance.Receipt(kind,code) ?? code switch
            {
                "starter-ready" => "Чтение starter в сеансе гостя доступно. Версия работающего клиента не проверена.",
                "starter-missing" or "starter-access-denied" or "starter-unconfirmed" or "tl-invalid" or "tlauncher-ambiguous" => DesktopApps.Explain(code),
                _ => null
            };
        if (kind is not (Id.AppCheckGta6 or Id.AppCheckGtaSession)) return null;
        var parts = code.Split('.');
        if (parts.Length != 3 || parts[0] != (kind == Id.AppCheckGta6 ? "gta" : "exit")) return null;
        string? session = parts[1] switch
        {
            "idle" => "Агент не ведёт сеанс игры.",
            "external" => "Обнаружена VODKA вне отслеживаемой игры. Проверьте окно и трей.",
            "unknown" => "Процессы не проверены.",
            _ when parts[1] is "game-window" or "game-process" or "game-related" or "exit-check" or "exit-unknown"
                or "slots-restoring" or "slots-decision" or "slots-preparing" or "slots-review" or "slots-sending"
                => DesktopApps.GameInterruption(parts[1]),
            _ => null
        };
        var flags = parts[2];
        if (session == null || flags.Length != (kind == Id.AppCheckGta6 ? 6 : 1)) return null;
        var result = flags[0] switch
        {
            'f' => session + " Файл блокировки свободен.",
            'b' => session + " Файл сохранений занят. Дождитесь выхода, не удаляйте блокировку.",
            'u' => session + " Доступ к блокировке не подтверждён.",
            _ => null
        };
        if (result == null || kind == Id.AppCheckGtaSession) return result;
        string[][] readings = [
            ["Файлы игры не найдены или найдены несколько копий.", "Обнаружена одна установка с игрой.", "Установка не проверена."],
            ["Пакет отсутствует. При создании комнаты понадобится загрузка.", "Пакет проверен.", "Пакет не проверен. Проверьте кэш."],
            ["Vice Link выключен в клубе.", "Vice Link разрешён.", "Проверьте связь с сервером F5."],
            ["Нужен вход гостя.", "Профиль гостя активен.", "Гостевой доступ не подтверждён. Проверьте разрешение аккаунтов и сеанс Windows."],
            ["Местный хост не запущен.", "Хост работает, комната недавно была в каталоге.", "Хост или каталог не подтверждён."]
        ];
        for (int i = 0; i < readings.Length; i++)
        {
            var value = flags[i + 1] - '0';
            if ((uint)value >= readings[i].Length) return null;
            result += " " + readings[i][value];
        }
        return result + " Подключение клиента проверяется в игре.";
    }
}
