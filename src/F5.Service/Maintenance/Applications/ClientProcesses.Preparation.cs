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

    /// <summary>Проверяет границы допуска и выбор клиента на синтетических сеансах.</summary>
    internal static void PreparationSelfTest()
    {
        var user = new Access(2, "user", false, 1, false);
        var admin = user with {Elevated=true, Admin=true};
        if (Incompatible(user,user) || Incompatible(admin,admin) ||
            !Incompatible(admin,user) || !Incompatible(admin,admin with {Admin=false}) ||
            !Incompatible(admin with {Type=2},admin) || !Incompatible(admin,null) ||
            RequiresRestart("ghub",[user],[user,admin],user) || !RequiresRestart("ghub",[],[admin],user))
            throw new Exception("Client privilege boundary");
        foreach (var other in new[]{user with {Session=3}, user with {Sid="other"}})
        {
            try { Incompatible(admin,other); throw new Exception("Cross-session preparation allowed"); }
            catch (InvalidOperationException e) when (e.Message==Untrusted) { }
        }
        foreach (var (kind,key) in new[]{(DeviceOpsDefaults.Commands.RgbSetupGhub,"ghub"),(DeviceOpsDefaults.Commands.RgbSetupMsi,"msi")})
        {
            var job = new Job(Guid.NewGuid().ToString("N"),kind,DateTimeOffset.UtcNow,State:"delivered",Origin:DeviceOpsDefaults.Server.AdminJobOrigin);
            var poll = new Poll(job,null,null,null);
            if (ForJob(poll,null)!=key || ForJob(poll with {CancelJobId=job.Id},null)!=null ||
                ForJob(poll with {Job=job with {Origin="guest"}},null)!=null)
                throw new Exception("Lighting preparation grant");
        }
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
            catch (InvalidOperationException e) when (e.Message is Busy or Revoked) { return new(409,"busy"); }
            catch (InvalidOperationException e) when (e.Message == Returned) { return new(409,"returned"); }
            catch (InvalidOperationException e) when (e.Message == Replaced) { return new(409,"changed"); }
            catch (TimeoutException) { return new(408,null); }
            catch (Exception e) when (e is not (OperationCanceledException or OutOfMemoryException)) { return new(409,null); }
        }
    }
}
