using F5.Shared;
using Microsoft.Data.Sqlite;

/// <summary>Представление диагностических событий станций из существующего журнала без дублирования записей.</summary>
internal sealed class StationDiagnostics(Database database)
{
    internal sealed record Entry(string Id, string StationId, string Component, DateTimeOffset At,
        DateTimeOffset ReceivedAt, string Severity, string Code, string? JobId, string Recommendation);
    private sealed record Rule(string Severity, string Recommendation);

    private static readonly Dictionary<string, Rule> Rules = new(StringComparer.Ordinal)
    {
        ["heartbeat-registration-rejected"] = new("error", "Сервер отклонил запрос heartbeat (401/403). Проверьте регистрацию, роль и локальный IPC; не сбрасывайте токены автоматически."),
        ["heartbeat-station-not-found"] = new("warning", "Маршрут heartbeat вернул 404. Проверьте наличие станции и совместимость версий."),
        ["heartbeat-server-unavailable"] = new("warning", "Heartbeat получил HTTP 5xx. Проверьте центральный журнал, сервер и обратный прокси."),
        ["heartbeat-timeout"] = new("warning", "Истекло ожидание heartbeat. Проверьте сеть и локальную службу; результат ранее отправленной операции может быть неизвестен."),
        ["heartbeat-ipc-access-denied"] = new("error", "Windows отказала в доступе к локальному IPC. Проверьте ACL и установку Service; не повышайте права Agent."),
        ["heartbeat-invalid-response"] = new("warning", "Ответ heartbeat повреждён или несовместим. Проверьте версии компонентов."),
        ["heartbeat-ipc-failed"] = new("warning", "Локальный канал Agent/Service прерван. Проверьте службу и её связь с сервером."),
        ["heartbeat-transport-failed"] = new("warning", "HTTP-транспорт не получил ответ. Проверьте DNS, маршрутизацию, HTTPS и сертификат."),
        ["heartbeat-request-failed"] = new("warning", "Запрос heartbeat не завершился. Проверьте журнал компонента."),
        ["server-address-recovered"] = new("warning", "Историческое событие: адрес ранее доверенного сервера восстановлен. Проверьте актуальные heartbeat обеих ролей."),
        ["disconnected"] = new("warning", "Проверьте сеть, HTTPS и доступность сервера. Не повторяйте незавершённое задание."),
        ["job-failed"] = new("error", "Откройте результат задания; проверьте состояние операции перед повтором."),
        ["job-declined"] = new("warning", "Проверьте ограничения задания и подтверждение администратора."),
        ["inventory-failed"] = new("warning", "Проверьте инвентаризацию, доступ к устройствам и состояние Windows."),
        ["hardware-failed"] = new("warning", "Проверьте службу, WMI и журнал оборудования."),
        ["ssh-repair-policy"] = new("warning", "Не подтверждена политика SSH после обновления. Проверьте локальный HTTPS, клуб и ключ развёртывания F5."),
        ["ssh-repair-account"] = new("warning", "Проверьте задачу F5DeviceOpsAgent и отдельную локальную учётную запись администратора SSH."),
        ["ssh-repair-conflict"] = new("warning", "Проверьте существующий OpenSSH, ключи и порт 22. F5 сохранил найденные настройки."),
        ["ssh-repair-external"] = new("warning", "Версия OpenSSH проверена. Сохранены внешние настройки доступа. Вход по ключу F5 требует отдельной проверки."),
        ["ssh-repair-stopped"] = new("warning", "Проверена версия OpenSSH. Служба sshd была остановлена и осталась в этом состоянии."),
        ["ssh-repair-rollback"] = new("error", InstallationStatus.SshIssueText("rollback")!),
        ["ssh-repair-rollback-failed"] = new("error", InstallationStatus.SshIssueText("rollback-failed")!),
        ["ssh-repair-unlisted"] = new("error", InstallationStatus.SshIssueText("unlisted")!),
        ["ssh-repair-capability"] = new("error", InstallationStatus.SshIssueText("capability")!),
        ["ssh-repair-restart"] = new("warning", InstallationStatus.SshIssueText("restart")!),
        ["ssh-repair-download"] = new("error", InstallationStatus.SshIssueText("download")!),
        ["ssh-repair-verification"] = new("error", InstallationStatus.SshIssueText("verification")!),
        ["ssh-repair-msi"] = new("error", InstallationStatus.SshIssueText("msi")!),
        ["ssh-repair-service"] = new("error", InstallationStatus.SshIssueText("service")!),
        ["ssh-repair-config"] = new("error", InstallationStatus.SshIssueText("config")!),
        ["ssh-repair-timeout"] = new("error", InstallationStatus.SshIssueText("timeout")!),
        ["ssh-repair-evidence"] = new("error", InstallationStatus.SshIssueText("evidence")!),
        ["ssh-repair-failed"] = new("error", "После обновления не подтверждена настройка SSH. Проверьте службу sshd и журнал службы F5 на станции."),
        ["software-failed"] = new("warning", "Проверьте доступность инвентаризации ПО и лаунчеров."),
        ["device-tests-error"] = new("error", "Повторите безопасную проверку устройства после сверки состояния."),
        ["device-tests-defect"] = new("warning", "Проверьте периферию, кабель и подключение; при необходимости замените устройство."),
        ["rgb-restore-board-failed"] = new("error", "Не удалось восстановить цвет платы. Проверьте Mystic Light и доступность платы в OpenRGB."),
        ["rgb-restore-dram-failed"] = new("error", "Не удалось восстановить цвет памяти. Проверьте Mystic Light, OpenRGB и драйвер PawnIO."),
        ["chrome-driver-failed"] = new("warning", "Проверьте доступ к Chrome for Testing и журнал службы. F5 повторит проверку драйвера через 10 минут."),
        ["rgb-sdk-failed"] = new("error", "Откройте подсветку ПК и повторите загрузку SDK Logitech. Проверьте доступ к Microsoft и Logitech."),
        ["rgb-sdk-reboot"] = new("warning", "Установщик Visual C++ запросил перезагрузку. Запланируйте её на свободное время."),
        ["rgb-package-failed"] = new("error", "Проверьте загрузку OpenRGB и подпись установщика PawnIO в журнале службы F5."),
        ["rgb-pawn-reboot"] = new("warning", "Для завершения установки PawnIO перезагрузите станцию, когда она освободится."),
        ["rgb-openrgb-fallback"] = new("info", "После ошибки MSI Center цвет применён через OpenRGB. При следующей смене цвета агент снова начнёт с MSI Center."),
        ["rgb-switch-failed"] = new("error", "Проверьте доступ к службам MSI, SDK OpenRGB и драйвер PawnIO. Подробности в истории команд."),
        [EventCodes.MouseLightingFailed] = new("error", "Проверьте установку G HUB, разрешение игровой подсветки и подключение мыши. Для удалённой команды причина указана в истории заданий."),
        ["rgb-keyboard-failed"] = new("error", "Не удалось изменить цвет клавиатуры. Проверьте подключение Redragon по USB и результат задания."),
        ["rgb-restore-keyboard-failed"] = new("error", "Не удалось восстановить цвет клавиатуры. Проверьте модель Redragon и проводное подключение."),
        ["rgb-restore-mouse-failed"] = new("error", "Не удалось восстановить цвет мыши за 3 попытки. Проверьте G HUB и доступ к мыши."),
        ["rgb-storage-failed"] = new("error", "Ошибка сохранения настроек подсветки. Проверьте доступ к профилю Windows."),
        ["local-rgb-failed"] = new("warning", "Проверьте RGB-профиль, подключение устройства и соответствующий SDK."),
        ["events-dropped"] = new("warning", "Часть событий утрачена. Проверьте сеть, частоту событий и свободное место."),
        ["worker-review"] = new("error", "Проверьте результат автоматизации вручную; не повторяйте неизвестное действие."),
        ["updater-failed"] = new("error", "Проверьте состояние обновления, журнал и подпись пакета; не повторяйте вслепую."),
        ["updater-rolled-back"] = new("warning", "Проверьте работоспособность восстановленной версии перед новой попыткой обновления."),
        ["migration-review"] = new("error", "Проверьте журнал миграции и наличие резервной копии."),
        ["migration-restored"] = new("warning", "Проверьте версию и сохранность конфигурации после восстановления."),
        ["ipc-timeout"] = new("warning", "Проверьте доступность службы и сервера; сверяйте результат ранее отправленной операции."),
        ["ipc-invalid-frame"] = new("warning", "Проверьте совместимость Agent и Service и состояние локального канала."),
        ["ipc-truncated-frame"] = new("warning", "Проверьте разрыв IPC-соединения и версии компонентов."),
        ["ipc-upstream-failed"] = new("warning", "Проверьте HTTPS и связь службы с сервером."),
        ["ipc-io-failed"] = new("warning", "Проверьте службу и состояние канала IPC."),
        ["ipc-unexpected-failure"] = new("error", "Проверьте журнал службы и состояние IPC; не повторяйте изменяющую операцию без сверки."),
        ["journal-invalid-records"] = new("warning", "Часть локальных событий повреждена или недопустима. Проверьте журнал и состояние диска."),
        ["journal-read-failed"] = new("warning", "Локальный журнал не прочитан; проверьте доступность и целостность файла."),
        ["journal-write-failed"] = new("error", "Локальная история может быть неполной. Проверьте права и свободное место."),
        ["journal-delivery-rejected"] = new("warning", "Сервер отклонил пакет событий; проверьте версии компонентов, время и авторизацию."),
        ["journal-delivery-failed"] = new("warning", "Доставка событий не подтверждена. Проверьте сеть и HTTPS."),
        ["component-spool-invalid"] = new("warning", "Повреждённые события Worker/Updater отброшены. Сверьте локальные журналы обслуживания."),
        ["component-spool-read-failed"] = new("warning", "Очередь Worker/Updater частично недоступна. Проверьте права и диск."),
        ["component-spool-delivery-rejected"] = new("warning", "Сервер не принял события Worker/Updater. Проверьте совместимость и регистрацию."),
        ["component-spool-delivery-failed"] = new("warning", "Не подтверждена доставка событий Worker/Updater. Проверьте связь и очередь."),
        ["component-spool-cleanup-failed"] = new("warning", "Не удалось удалить локальную запись после обработки. Проверьте права и свободное место."),
        ["network-monitor-failed"] = new("warning", "Проверьте сетевой мониторинг Service; отсутствие измерения не подтверждает обрыв."),
        ["result-delivery-failed"] = new("warning", "Результат задания не принят; сверяйте его состояние, не выдавайте повторное задание."),
        ["desktop-operation-failed"] = new("error", "Проверьте рабочий стол вручную; результат операции не подтверждён."),
        ["realtime-unavailable"] = new("warning", "Канал уведомлений недоступен. Проверьте WebSocket, HTTPS и регистрацию станции; обычный REST heartbeat остаётся резервом."),
        ["realtime-wake-failed"] = new("warning", "Не удалось обработать сигнал обновления. Проверьте локальный канал службы; сверяйте задания по REST."),
        ["updater-agent-resume-failed"] = new("warning", "Проверьте восстановление Agent после обновления и задачу планировщика вручную.")
    };

    /// <summary>Возвращает события существующих станций за семь дней по времени поступления.</summary>
    internal static string? FilterError(string? stationId,string? component,string? severity)
    {
        if (stationId != null && !Guid.TryParseExact(stationId, "N", out _)) return "Неверный ID станции.";
        if (component != null && component is not ("agent" or "service" or "worker" or "updater")) return "Неизвестный компонент.";
        if (severity != null && severity is not ("error" or "warning")) return "Неизвестный уровень диагностики.";
        return null;
    }

    internal Entry[] Read(string? stationId, string? component, string? severity, int limit)
    {
        if (FilterError(stationId,component,severity) is {} error) throw new InvalidDataException(error);
        var codes = Rules.Where(x => severity == null || x.Value.Severity == severity).Select(x => x.Key).ToArray();
        var parameters = new List<(string Name, object? Value)>
        {
            ("$cut", Database.Time(DateTimeOffset.UtcNow.AddDays(-7))), ("$pc", stationId),
            ("$source", component), ("$limit", Math.Clamp(limit, 1, 200))
        };
        var placeholders = codes.Select((code, i) => { var key = "$code" + i; parameters.Add((key, code)); return key; }).ToArray();
        using var c = database.Open();
        // Only fixed codes are projected. json_valid protects against an unreadable legacy payload.
        var sql = """
            SELECT e.pc,e.source,e.payload FROM events e
            INNER JOIN agents a ON a.id=e.pc
            WHERE e.received >= $cut
              AND e.source IN ('agent','service','worker','updater')
              AND ($pc IS NULL OR e.pc=$pc) AND ($source IS NULL OR e.source=$source)
              AND (CASE WHEN json_valid(e.payload) THEN json_extract(e.payload,'$.Code') ELSE NULL END) IN (
            """ + string.Join(",", placeholders) + ") ORDER BY e.received DESC,e.seq DESC LIMIT $limit";
        using var cmd = Database.Command(c, null, sql, parameters.ToArray());
        using var reader = cmd.ExecuteReader();
        var result = new List<Entry>();
        while (reader.Read())
        {
            var pc = reader.GetString(0);
            var source = reader.GetString(1);
            EventStore.Row row;
            try { row = Database.Decode<EventStore.Row>(reader.GetString(2)); }
            catch (Exception e) when (e is System.Text.Json.JsonException or InvalidDataException) { continue; }
            if (!Guid.TryParseExact(pc, "N", out _) || !Guid.TryParseExact(row.Id, "N", out _) ||
                row.Source != source || row.Code == null || !Rules.TryGetValue(row.Code, out var rule) ||
                !(ComponentEventSpool.SourceValid(source) ? ComponentEventSpool.CodeValid(source, row.Code) : EventCodes.Valid(row.Code)))
                continue;
            var job = Guid.TryParseExact(row.JobId, "N", out _) ? row.JobId : null;
            result.Add(new(row.Id, pc, source, row.At, row.Received, rule.Severity, row.Code, job, rule.Recommendation));
        }
        return result.ToArray();
    }

    /// <summary>Проверяет проекцию, фильтры, дедупликацию и отсутствие событий удалённых станций.</summary>
    internal static void SelfTest()
    {
        var root = Path.Combine(Path.GetTempPath(), "f5-station-diagnostics-" + Guid.NewGuid().ToString("N"));
        try
        {
            var db = new Database(root);
            var pc = Guid.NewGuid().ToString("N");
            var other = Guid.NewGuid().ToString("N");
            using (var c = db.Open())
            using (var t = c.BeginTransaction())
            {
                Database.Put(c,t,"agents",pc,"{}");
                Database.Put(c,t,"agents",other,"{}");
                t.Commit();
            }
            var events = new EventStore(db);
            var now = DateTimeOffset.UtcNow;
            var failed = new ClientEvent(Guid.NewGuid().ToString("N"),now,"job-failed",Guid.NewGuid().ToString("N"));
            if (!events.Append(pc,"agent",new([failed,failed,new(Guid.NewGuid().ToString("N"),now,"connected")])) ||
                !events.Append(pc,"service",new([new(Guid.NewGuid().ToString("N"),now,"ipc-timeout"),new(Guid.NewGuid().ToString("N"),now,"realtime-unavailable")])) ||
                !events.Append(other,"updater",new([new(Guid.NewGuid().ToString("N"),now,"updater-failed")])))
                throw new InvalidOperationException("Diagnostic test events rejected.");
            var view = new StationDiagnostics(db);
            if (view.Read(null,null,null,200).Length != 4 ||
                view.Read(pc,"agent","error",200).Single().Id != failed.Id ||
                !view.Read(pc,null,"warning",200).Select(x=>x.Code).ToHashSet().SetEquals(new[]{"ipc-timeout","realtime-unavailable"}) ||
                view.Read(null,"updater",null,1).Single().StationId != other)
                throw new InvalidOperationException("Station diagnostic projection failed.");
            if(!new EventStore(db).Append(pc,"service",new([new(Guid.NewGuid().ToString("N"),now,"heartbeat-registration-rejected"),new(Guid.NewGuid().ToString("N"),now,"server-address-recovered")]))||
                !view.Read(pc,"service","error",200).Any(x=>x.Code=="heartbeat-registration-rejected")||
                !view.Read(pc,"service","warning",200).Any(x=>x.Code=="server-address-recovered"))
                throw new InvalidOperationException("Connection diagnostic projection failed.");
            foreach(var code in new[]{"chrome-driver-ready","chrome-driver-failed","rgb-sdk-failed","rgb-sdk-reboot"}){
                if(!new EventStore(db).Append(pc,"service",new([new(Guid.NewGuid().ToString("N"),now,code)]))||
                    view.Read(pc,"service",null,200).Any(x=>x.Code==code)!=(code!="chrome-driver-ready"))
                    throw new InvalidOperationException("Provisioning diagnostic projection: "+code);
            }
            var lighting=new[]{EventCodes.MouseLightingFailed,"rgb-keyboard-failed","rgb-switch-failed",
                "rgb-restore-mouse-failed","rgb-restore-keyboard-failed","rgb-restore-board-failed","rgb-restore-dram-failed"}
                .Select(code=>new ClientEvent(Guid.NewGuid().ToString("N"),now,code,Guid.NewGuid().ToString("N"))).ToArray();
            if(!new EventStore(db).Append(pc,"agent",new([..lighting,..lighting])))
                throw new InvalidOperationException("Lighting events rejected.");
            var errors=view.Read(pc,"agent","error",200);
            foreach(var item in lighting)
                if(errors.SingleOrDefault(x=>x.Code==item.Code)?.JobId!=item.JobId)
                    throw new InvalidOperationException("Lighting failure missing or duplicated in station diagnostics: "+item.Code);
            try { view.Read(null,"server",null,1); throw new InvalidOperationException("Invalid filter accepted."); }
            catch (InvalidDataException) { }
            using(var c = db.Open()) Database.Execute(c,null,"DELETE FROM agents WHERE id=$id",("$id",other));
            if (view.Read(null,"updater",null,200).Length != 0)
                throw new InvalidOperationException("Removed station visible.");
        }
        finally { SqliteConnection.ClearAllPools(); Directory.Delete(root,true); }
    }
}
