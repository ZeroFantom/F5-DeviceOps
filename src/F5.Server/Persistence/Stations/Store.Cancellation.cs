using CommandId = F5.Shared.DeviceOpsDefaults.Commands;
using System.Security.Cryptography;
using F5.Shared;

sealed partial class Store
{
    static readonly TimeSpan RobloxResultWindow = TimeSpan.FromMinutes(5);
    static bool RetiredOrigin(string? origin) => origin is "telegram" or "telegram-chat";
    static bool RetiredJob(AgentRecord station, Job job) => RetiredOrigin(job.Origin) ||
        station.Policy is { Telegram: true } plan && plan.Steps.Any(step => step.JobId == job.Id);

    /// <summary>При открытии базы отменяет невыданные задания и шаги прежней интеграции.
    /// Для уже выданных заданий запрашивает отмену и сохраняет возможность получить фактический результат.</summary>
    void RetireBotWork()
    {
        var changed = new Dictionary<string, AgentRecord>();
        var now = DateTimeOffset.UtcNow;
        foreach (var station in records)
        {
            bool retiredPlan = station.Policy is { Telegram: true };
            bool Pending(Job job) => job.State == "queued" || job.State == "delivered" && !job.CancelRequested;
            bool Retired(Job job) => Pending(job) && RetiredJob(station, job);
            if (!station.Jobs.Any(Retired) && !(retiredPlan && station.Policy!.Steps.Any(step => step.State == "waiting")))
                continue;

            var updated = Copy(station);
            for (var i = 0; i < updated.Jobs.Count; i++)
            {
                var job = updated.Jobs[i];
                if (!Retired(job)) continue;
                updated.Jobs[i] = job with
                {
                    State = job.State == "queued" ? "cancelled" : job.State,
                    Result = job.State == "queued" ? "Канал управления отключён до доставки." : job.Result,
                    CancelRequested = job.State == "delivered",
                    Updated = now,
                    CancelledBy = "server"
                };
            }
            if (updated.Policy is { } plan)
            {
                var steps = plan.Status(updated, now);
                if (retiredPlan)
                    steps = steps.Select(step => step.State == "waiting" ? step with { State = "cancelled" } : step).ToArray();
                updated = updated with { Policy = plan with { Steps = steps } };
            }
            changed.Add(updated.Id, updated);
        }
        if (changed.Count == 0) return;
        SaveMany(changed.Values);
        for (var i = 0; i < records.Count; i++)
            if (changed.TryGetValue(records[i].Id, out var updated)) records[i] = updated;
    }

    /// <summary>До выдачи отмена окончательная. После выдачи результат подтверждает только исполнитель.</summary>
    internal Job? CancelJob(string id, string jobId, string actor, bool active)
    {
        lock (gate)
        {
            var station = FindStation(id);
            if (station == null)
                return null;
            station = ExpiredCopy(station);
            var index = station.Jobs.FindIndex(j => j.Id == jobId);
            if (index < 0)
                return null;
            var job = station.Jobs[index];
            if (job.State == "queued")
                job = job with
                {
                    State = "cancelled",
                    Result = "Отменено администратором до доставки.",
                    Progress = null,
                    Updated = DateTimeOffset.UtcNow,
                    CancelledBy = actor
                };
            else if (job.State == "delivered" && active && !job.CancelRequested)
                job = job with
                {
                    CancelRequested = true,
                    CancelledBy = actor,
                    Updated = DateTimeOffset.UtcNow
                };
            else
                return job;
            station = Copy(station);
            station.Jobs[index] = job;
            Save(station);
            Changed?.Invoke();
            if (job.CancelRequested)
                Queued?.Invoke(id, MaintenanceJobs.Privileged(job.Kind));
            return job;
        }
    }

    // Poll may deliberately withhold the payload (a paused client or one-shot launch).
    // Only the executing role receives the cancellation signal, never a second launch permit.
    /// <summary>Возвращает запрос отмены только той роли, которая получила команду.</summary>
    internal string? PendingCancellation(string id, bool service)
    {
        lock (gate)
            return FindStation(id)?.Jobs.Find(j =>
                j.State == "delivered" && j.CancelRequested && MaintenanceJobs.Privileged(j.Kind) == service)?.Id;
    }

    /// <summary>Переводит просроченные задания в конечное состояние.</summary>
    static bool Expire(AgentRecord a)
    {
        var changed = false;
        var now = DateTimeOffset.UtcNow;
        for (int i = 0; i < a.Jobs.Count; i++)
        {
            var j = a.Jobs[i];
            if (MaintenanceJobs.Restart(j.Kind) && j.State == "delivered" && now - j.Created > TimeSpan.FromHours(24))
                a.Jobs[i] = j with
                {
                    State = "expired",
                    Progress = null,
                    Result = "Нет подтверждения перезагрузки за 24 часа.",
                    Updated = now
                };
            else if (j is { Kind: RobloxLaunch.Command, State: "delivered" } &&
                now - (j.GameDeliveredAt ?? j.Created) > RobloxResultWindow)
                a.Jobs[i] = j with
                {
                    State = "expired",
                    Progress = null,
                    Result = "Roblox Player не подтвердил запуск вовремя. Перед повтором проверьте клиент и установщик на ПК.",
                    Updated = now
                };
            else if (GameRecovery.Guide(j.Kind) != null && j.State == "delivered" &&
                now - (j.GameDeliveredAt ?? j.Created) > TimeSpan.FromMinutes(120))
                a.Jobs[i] = j with
                {
                    State = "expired",
                    Progress = null,
                    Result = "Подтверждение команды не получено за 120 минут. Не повторять автоматически; проверьте состояние лаунчера и зафиксируйте итог.",
                    Updated = now
                };
            else if ((j.State == "queued" ||
                (j.State == "delivered" && !MaintenanceJobs.Privileged(j.Kind))) &&
                now - j.Created > TimeSpan.FromMinutes(j.State == "delivered" ? (j.Kind is CommandId.AgentFullscreen or
                OpenRgbCommand.Kind ? 2 : 120) : j.Kind == OpenRgbCommand.Kind ? 2 : MaintenanceCommandCatalog.Find(j.Kind)?.QueueMinutes ?? 30))
                a.Jobs[i] = j with
                {
                    State = "expired",
                    Progress = null,
                    Result = j.State == "queued" ? "Истёк срок доставки. Задание не передавалось." : "Истёк срок ожидания результата; фактическое выполнение не подтверждено. Проверьте ПК перед повтором.",
                    Updated = now
                };
            if (j.CancelRequested && a.Jobs[i].State == "expired")
                a.Jobs[i] = a.Jobs[i] with
                {
                    CancelRequested = false,
                    Result = "Отмена не подтверждена. " + a.Jobs[i].Result
                };
            if (!ReferenceEquals(j, a.Jobs[i]))
                changed = true;
        }

        return changed;
    }
}
