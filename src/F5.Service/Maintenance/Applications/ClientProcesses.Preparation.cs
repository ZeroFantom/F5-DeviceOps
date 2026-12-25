using F5.Shared;
using System.Diagnostics;
using System.Text.Json;

/// <summary>Привязывает исправление прав к текущему заданию уже авторизованного Agent.</summary>
internal static partial class ClientProcesses
{
    /// <summary>Из ответа сервера берём только фактические задания и признаки блокировки.</summary>
    sealed record Poll(Job? Job, Job? ServiceJob, string? CancelJobId, RecordingOrder? Recording);
    /// <summary>Задание, разрешённый клиент и экземпляр Agent, которому выдано задание.</summary>
    sealed record Grant(string Id, string Key, uint AgentPid, long AgentStart);

    /// <summary>Выводит имя приложения только из ответа сервера и подтверждённого предложения службы.</summary>
    static string? ForJob(Poll? poll, HubClientOffer? hub)
    {
        if (poll == null || poll.Recording != null || poll.CancelJobId != null) return null;
        if (poll.ServiceJob != null)
            return poll.Job == null && hub?.Matches(poll.ServiceJob) == true ? "ghub" : null;
        var job = poll.Job;
        if (job is not {State:"delivered", CancelRequested:false, Origin:DeviceOpsDefaults.Server.AdminJobOrigin or "telegram",
            BrowserChanges:null, MouseAfterGHub:null, ConfirmNvidiaAppTerms:false, ConfirmNvidiaBundle:false,
            RestartReason:null, RestartConsent:null, WaitForDesktop:false, GameMaintenanceWindowId:null} ||
            !Guid.TryParseExact(job.Id,"N",out _) || !MaintenanceJobs.Valid(job.Kind, job.Color)) return null;
        return ManagedClientIdentity.ForLighting(job.Kind);
    }

    /// <summary>Хранит одно короткое разрешение на станцию и защищает от повторного использования после heartbeat.</summary>
    internal sealed class Preparation
    {
        static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
        readonly object gate = new();
        readonly Dictionary<string,long> used = new(StringComparer.Ordinal);
        Grant? current;
        long expires;

        /// <summary>Отменяет старое разрешение при смене задания, процесса агента или отмене команды.</summary>
        internal void Observe(uint pid, string body, HubClientOffer? hub)
        {
            Grant? next = null;
            try
            {
                var poll = JsonSerializer.Deserialize<Poll>(body, Web);
                if (pid is >0 and <=int.MaxValue && ForJob(poll,hub) is {} key)
                {
                    using var agent = Process.GetProcessById((int)pid);
                    next = new((poll!.Job ?? poll.ServiceJob!).Id, key, pid, agent.StartTime.ToUniversalTime().Ticks);
                }
            }
            catch (Exception e) when (e is not OutOfMemoryException) { /* Любая неопределённость отзывает разрешение. */ }
            lock (gate)
            {
                current = next;
                expires = Environment.TickCount64 + 35_000;
            }
        }

        /// <summary>Проверяет свежесть связи и потребляет разрешение до первого действия, даже если операция завершится ошибкой.</summary>
        Grant? Take(uint pid, string? id)
        {
            lock (gate)
            {
                long now = Environment.TickCount64;
                foreach (var old in used.Where(p => p.Value < now).Select(p => p.Key).ToArray()) used.Remove(old);
                if (current == null || now >= expires || current.AgentPid != pid || current.Id != id ||
                    !used.TryAdd(current.Id, now + 60 * 60_000)) return null;
                return current;
            }
        }

        /// <summary>Принимает только идентификатор выданного задания. Имена программ, пути и PID клиент не задаёт.</summary>
        internal async Task<LocalAgentReply> Run(uint pid, LocalAgentRequest request, CancellationToken ct)
        {
            if (request != new LocalAgentRequest("", "", "PREPARE", "application", request.Body) ||
                Take(pid,request.Body) is not {} grant) return new(403,null);
            bool Allowed()
            {
                lock (gate) return current == grant && Environment.TickCount64 < expires;
            }
            try
            {
                using var agent = Process.GetProcessById((int)pid);
                if (agent.StartTime.ToUniversalTime().Ticks != grant.AgentStart) return new(403,null);
                await Execute(grant.Key, false, agent, Allowed, ct);
                return new(200,null);
            }
            catch (InvalidOperationException e) when (e.Message == Updating) { return new(409,"installer"); }
            catch (InvalidOperationException e) when (e.Message == Untrusted) { return new(409,"unverified"); }
            catch (TimeoutException) { return new(408,null); }
            catch (Exception e) when (e is not (OperationCanceledException or OutOfMemoryException)) { return new(409,null); }
        }
    }
}
