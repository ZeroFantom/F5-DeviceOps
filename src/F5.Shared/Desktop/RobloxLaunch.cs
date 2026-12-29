namespace F5.Shared;

/// <summary>Команда без пользовательских аргументов. Результат подтверждает окно Player, но не вход в аккаунт или подключение к игре.</summary>
public static class RobloxLaunch
{
    /// <summary>Запуск с правом однократного восстановления через установщик издателя.</summary>
    public const string Command = DeviceOpsDefaults.Commands.AppOpenRoblox;
    /// <summary>Имя издателя из проверенного Windows сертификата файла.</summary>
    public const string Publisher = "Roblox Corporation";

    /// <summary>Отдельные коды для неизменённого клиента, запуска после восстановления и уже открытого окна.</summary>
    public const string Opened = "rbx-open", Existing = "rbx-existing", Local = "rbx-local", Restored = "rbx-restored";
    /// <summary>Причины остановки без передачи локальных путей и содержимого hosts.</summary>
    public const string Busy = "rbx-busy", Signature = "rbx-signature", Download = "rbx-download",
        Installer = "rbx-installer", Unconfirmed = "rbx-unconfirmed", Access = "rbx-access",
        Session = "rbx-session", Timeout = "rbx-timeout", Ambiguous = "rbx-ambiguous", VersionMismatch = "rbx-version";
    const string Hosts = ":hosts";

    /// <summary>Помечает обнаруженное переопределение домена Roblox, не раскрывая адреса в журнале.</summary>
    public static string Report(string code, bool hosts) => hosts ? code + Hosts : code;

    /// <summary>Возвращает только известные результаты с флагом подтверждённого окна. Чужая квитанция не подтверждает запуск.</summary>
    public static (bool Success, string Text)? Result(string? command, string? code)
    {
        if (command != Command || code == null || code.Length > 40) return null;
        var hosts = code.EndsWith(Hosts, StringComparison.Ordinal);
        var status = hosts ? code[..^Hosts.Length] : code;
        var description = status switch
        {
            Existing => "окно Player уже открыто в этом сеансе. Второй экземпляр не запускался.",
            Opened => "окно Player подтверждено. Вход в аккаунт выполняет игрок.",
            Local => "окно Player подтверждено. Сверить версию с издателем не удалось. Проверьте сеть.",
            Restored => "после запуска установщика подтверждено окно Player. Вход в аккаунт выполняет игрок.",
            Busy => "уже работает клиент или установщик без подтверждённого окна Player. Проверьте станцию перед повтором.",
            Signature => "не удалось подтвердить подпись Roblox Corporation или тип файла. Проверьте установку и сертификаты Windows.",
            Download => "не удалось получить установщик с setup.rbxcdn.com. Проверьте DNS, HTTPS и доступ к сети.",
            Installer => "установщик не завершил восстановление. Проверьте окно установщика и наличие Roblox Player.",
            Unconfirmed => "окно Player не подтверждено. Проверьте сообщения клиента на ПК перед повторным запуском.",
            Access => "не удалось безопасно открыть локальные файлы. Проверьте права и папки установки Roblox.",
            Session => "сеанс или задание изменились. Проверьте открытые окна на ПК перед повтором.",
            Timeout => "время ожидания истекло. Проверьте состояние Player и установщика на ПК.",
            VersionMismatch => "окно Player найдено, но подтвердить актуальную версию запущенного файла не удалось. Проверьте обновление в клиенте.",
            Ambiguous => "обнаружены разные копии Player. Проверьте установку в профиле игрока.",
            _ => null
        };
        if (description == null) return null;
        var hint = hosts ? " В hosts есть записи Roblox. Проверьте их у администратора сети." : "";
        return (status is Opened or Existing or Local or Restored, "Roblox · " + description + hint);
    }
}
