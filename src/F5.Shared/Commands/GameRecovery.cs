namespace F5.Shared;

/// <summary>Подтверждение операции восстановления игры с возможным уточнением требуемого действия.</summary>
public record GameRecoveryRequest(bool Confirm, string? Action = null);

/// <summary>Название игры, ссылка на справку издателя и инструкция для сотрудника клуба.</summary>
public record GameRecoveryGuide(string Name, string Url, string Steps);

/// <summary>Сопоставляет поддерживаемые операции с играми, идентификаторами Steam и инструкциями по обслуживанию.</summary>
public static class GameRecovery
{
    /// <summary>Возвращает внутренний ключ игры для команды целевого обновления.</summary>
    public static string? UpdateGame(string? kind) => kind switch
    {
        "game-update-pubg" => "pubg",
        "game-update-phasmophobia" => "phasmophobia",
        _ => null
    };

    /// <summary>Выбирает идентификатор приложения Steam для поддерживаемой команды обновления.</summary>
    public static string? UpdateAppId(string? kind) => UpdateGame(kind) switch
    {
        "pubg" => "578080",
        "phasmophobia" => "739630",
        _ => null
    };

    /// <summary>Возвращает пошаговую справку для конкретной операции или пустое значение для неизвестной игры.</summary>
    public static GameRecoveryGuide? Guide(string kind) => kind switch
    {
        "game-update-pubg" =>
            new("PUBG: BATTLEGROUNDS", "https://help.steampowered.com/en/faqs/view/71AB-698D-57EB-178C",
            "Откройте страницу именно PUBG: BATTLEGROUNDS в библиотеке Steam. Обновите игру штатной кнопкой; дождитесь окончания и проверьте запуск."),
        "game-update-phasmophobia" =>
            new("Phasmophobia", "https://help.steampowered.com/en/faqs/view/71AB-698D-57EB-178C",
            "Откройте страницу именно Phasmophobia в библиотеке Steam. Обновите игру штатной кнопкой; дождитесь окончания и проверьте запуск."),
        "game-recovery-roblox" =>
            new("Roblox", "https://en.help.roblox.com/hc/en-us/articles/203312870-General-Desktop-Roblox-Issues",
            "Закройте Roblox штатно. Проверьте обновление клиента и запуск; переустановка только вручную после согласования."),
        "game-recovery-pubg" =>
            new("PUBG", "https://support.pubg.com/hc/en-us/articles/18408669229465-How-to-verify-the-integrity-of-game-files", "Закройте игру. Steam → Библиотека → Свойства PUBG → Установленные файлы → Проверить целостность. После завершения проверьте запуск."),
        "game-recovery-fortnite" =>
            new("Fortnite", "https://www.epicgames.com/help/c-32735058/c-36403860/a17813569?lang=en-US",
            "Закройте игру. Epic Games Launcher → Библиотека → Fortnite → Управление → Проверить. Дождитесь окончания и проверьте запуск."),
        "game-recovery-phasmophobia" =>
            new("Phasmophobia", "https://help.steampowered.com/en/faqs/view/0C48-FCBD-DA71-93EB",
            "Закройте игру. Steam → Свойства Phasmophobia → Установленные файлы → Проверить целостность. Проверьте запуск и подключение."),
        "game-recovery-warzone" =>
            new("Warzone", "https://support.activision.com/content/atvi/support/web/en/warzone-2/articles/warzone-2-pc-troubleshooting.html", "Закройте игру. Убедитесь, что установлен пакет Warzone; запустите штатную проверку Steam или Scan and Repair Battle.net. FlaUI поддерживает только однозначную область Call of Duty/Warzone в Battle.net; финальное подтверждение ремонта вручную. Не отключайте защиту."),
        _ => null
    };
}
