using F5.Shared;

/// <summary>Поясняет отказ уже выполненной проверки. Не выдаёт допуск и не возвращает реквизиты SSH.</summary>
internal static class LegacyTransitionDiagnostics
{
    const string Preparation = "Откройте «Оборудование → Подготовка» и перепроверьте SSH на этом ПК.";

    /// <summary>Сверяет запись станции и коллизии привязок без изменения доверия. При ожидаемой фоновой проверке оставляет описание очереди вызывающему коду.</summary>
    internal static string? SshIssue(Database db, string id, SshProfile policy, DateTimeOffset now)
    {
        using var c = db.Open();
        var row = EquipmentHistory.Read<StationSshTrust.Candidate>(c, null, StationSshTrust.Key(id));
        if (row == null || row.Id != id)
            return "Для этого ПК нет подтверждённой привязки SSH. " + Preparation;
        if (row.State == "conflict" || row.Conflict != null || StationSshTrust.Collision(c, null, id, row.Ip, row.HostPublicKey))
            return "Конфликт привязки SSH. Сверьте адрес и отпечаток ключа в «Оборудование → Подготовка».";
        if (row.ServerPublicKey != policy.PublicKey || row.AdminUser != policy.AdminUser ||
            row.EvidenceIssue is "server-key" or "admin" or "policy-unavailable")
            return "Привязка SSH не согласована с политикой клуба. Сверьте ключ сервера и учётную запись в настройках подключения.";
        if (row.EvidenceIssue != null || row.ProbeState == "unconfirmed")
            return "Последний отчёт станции не подтверждает доступ по SSH. " + Preparation;
        if (row.ObservedAt > now.AddMinutes(2) || row.LastProbe > now)
            return "Время проверки SSH опережает время сервера. Сверьте часы сервера и станции.";
        return row.ProbeState switch
        {
            "checking" when row.LastProbe is { } start && now - start <= TimeSpan.FromMinutes(1)
                => "Запрошена проверка SSH. Ожидается результат входа.",
            "checking" => "Своевременный ответ на проверку SSH не получен. " + Preparation,
            "read-only" => "Последний вход по SSH прошёл без прав администратора. " + Preparation,
            "windows-server" => "При проверке SSH обнаружен Windows Server. Сверьте выбранный ПК и его адрес.",
            "trust-review" => "Требуется проверка доверия SSH. " + Preparation,
            "unsupported" => "Проверьте доступность клиента SSH и ключа на сервере F5.",
            "denied" => "Вход по SSH или идентичность станции не подтверждены. " + Preparation,
            "invalidated" => "Условия изменились во время проверки SSH. " + Preparation,
            null when !StationSshTrust.AutoEligible(row, policy, now)
                => "Вход по SSH ещё не подтверждён. " + Preparation,
            _ => null
        };
    }

    /// <summary>Конкретизирует отказ диагностики компонентов после проверки установленной версии.</summary>
    internal static string ComponentIssue(SshDeployment.ComponentDiagnostic? report) => report switch
    {
        null => "Нет подтверждённого ответа диагностики компонентов по SSH. " + Preparation,
        { Service: "stopped" } => "Служба F5 была остановлена. Проверьте её состояние на станции.",
        { Service: not "running" } => "Работа службы F5 не подтверждена. Проверьте установку службы.",
        { AgentFiles: not "present" } => "Не подтверждён каталог Agent. Проверьте установку агента на ПК.",
        { ServiceFiles: not "present" } => "Не подтверждён каталог Service. Проверьте установку службы на ПК.",
        { UpdaterVersion: null } => "Версию Updater прочитать не удалось. Проверьте установку Updater.",
        _ => "Версия Updater не подходит для перехода со старого комплекта. Сверьте «Версии на ПК»."
    };

    /// <summary>Наблюдение Win32_LogonSession помогает выбрать следующий шаг, но не доказывает наличие или отсутствие пользователя.</summary>
    internal static string PreflightIssue(SshDeployment.ComponentDiagnostic report) =>
        report.InteractiveLogons == "present"
            ? "Обнаружены признаки входа в Windows. Проверьте локальные и RDP-сеансы. Блокировка экрана не завершает сеанс."
            : "Не удалось подтвердить условия перехода по SSH. Проверьте сеансы Windows, загрузку, тома и историю UWF.";

    /// <summary>После обновления доверия или устаревания отчёта не показывает причину прежней проверки как текущую.</summary>
    internal static bool RecentWait(DateTimeOffset? at, DateTimeOffset? login, DateTimeOffset now) =>
        at is { } checkedAt && login <= checkedAt && checkedAt <= now && now - checkedAt <= TimeSpan.FromMinutes(3);
}
