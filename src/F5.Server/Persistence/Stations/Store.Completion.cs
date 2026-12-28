using CommandId = F5.Shared.DeviceOpsDefaults.Commands;
using System.Security.Cryptography;
using F5.Shared;

sealed partial class Store
{
    /// <summary>Сохраняет явный локальный отчёт периферии с действующим PIN-сеансом, без повторного запуска теста.</summary>
    internal bool SaveLocalPeripheralReport(string id, LocalPeripheralReport report)
    {
        lock (gate)
        {
            var a = FindStation(id);
            var r = report.Result;
            if (a == null || r == null || !Guid.TryParseExact(report.Id, "N", out _) ||
                !PinStatus(id, report.Session).SessionValid || !a.PinProtection || r.State != "completed" ||
                r.Summary != DiagnosticFindings.PeripheralIssue && r.Summary != DiagnosticFindings.PeripheralNoIssue ||
                r.Findings == null || !DiagnosticFindings.Valid(CommandId.DeviceTestLocal, r.Findings) ||
                !DiagnosticFindings.ValidNote(CommandId.DeviceTestLocal, r) ||
                r.Summary == DiagnosticFindings.PeripheralNoIssue && r.Findings.Any(f => f.State == "attention"))
                return false;
            var existing = a.Jobs.FirstOrDefault(j => j.Id == report.Id);
            if (existing != null)
                return existing.Kind == CommandId.DeviceTestLocal && existing.Origin == "local-pin" &&
                    existing.State == r.State && existing.Result == r.Summary && existing.OperatorNote == r.OperatorNote &&
                    (existing.Findings ?? []).SequenceEqual(r.Findings);
            a = Copy(ExpiredCopy(a));
            if (a.Jobs.Any(j => j.State is "queued" or "delivered"))
                return false;
            var now = DateTimeOffset.UtcNow;
            a.Jobs.Add(new(
                report.Id,
                CommandId.DeviceTestLocal,
                now,
                "completed",
                r.Summary,
                now,
                Findings: r.Findings,
                Origin: "local-pin",
                OperatorNote: r.OperatorNote));
            while (a.Jobs.Count > 100)
                a.Jobs.RemoveAt(0);
            Save(a);
            Changed?.Invoke();
            return true;
        }
    }

    /// <summary>Сохраняет терминальный результат доставленного задания соответствующей роли.</summary>
    /// <param name="id">ID авторизованной станции.</param>
    /// <param name="jobId">ID задания.</param>
    /// <param name="r">Проверенный результат и допустимые диагностические признаки.</param>
    /// <param name="service">Признак роли Service.</param>
    /// <returns>Истина при сохранении или совпадении уже принятого результата; ложь при конфликте, неверной роли или состоянии.</returns>
    public bool Complete(string id, string jobId, JobResult r, bool service)
    {
        lock (gate)
        {
            var a = FindStation(id);
            if (a == null)
                return false;
            a = ExpiredCopy(a);
            var i = a.Jobs.FindIndex(j => j.Id == jobId);
            if (i < 0)
                return false;
            var job = a.Jobs[i];
            if (MaintenanceJobs.Privileged(job.Kind) != service || r.State == "cancelled" && !job.CancelRequested ||
                !DiagnosticFindings.ValidNote(job.Kind, r) || !DiagnosticFindings.Valid(job.Kind, r.Findings) ||
                r.Findings != null && !service && job.Kind != CommandId.DeviceTestLocal ||
                r.Findings != null && job.Kind == CommandId.DeviceTestLocal && (r.State != "completed" ||
                r.Summary != DiagnosticFindings.PeripheralIssue && r.Summary != DiagnosticFindings.PeripheralNoIssue ||
                r.Summary == DiagnosticFindings.PeripheralNoIssue && r.Findings.Any(f => f.State == "attention")) ||
                r.State != "completed" && r.Findings?.Any(f => f.State != "unknown") == true)
                return false;
            if (job.State == r.State && job.Result == r.Summary && job.OperatorNote == r.OperatorNote &&
                (job.Findings ?? []).SequenceEqual(r.Findings ?? []))
                return true;
            if (job.State != "delivered")
                return false;
            // A real success or failure can race the request. Keep the initiator in the audit trail.
            // Confirmed cancellations retain the flag to distinguish retries from never-delivered work.
            a = Copy(a);
            a.Jobs[i] = job with
            {
                State = r.State,
                Result = r.Summary,
                Findings = r.Findings,
                OperatorNote = r.OperatorNote,
                CancelRequested = r.State == "cancelled",
                Progress = null,
                Updated = DateTimeOffset.UtcNow
            };
            var done = a.Jobs[i];
            if (!LinuxStation(a) && done is { State: "completed", Origin: F5.Shared.DeviceOpsDefaults.Server.AdminJobOrigin } &&
                (OpenRgbMachine.ColorJob(done.Kind) || MaintenanceJobs.MsiColor(done.Kind) ||
                done.Kind is CommandId.RgbPc or CommandId.RgbMouse or CommandId.RgbKeyboardPersist or
                CommandId.RgbKeyboardRestore) && MaintenanceJobs.Valid(done.Kind, done.Color))
            {
                var targets = a.DesiredRgb ?? new RgbTargets();
                if (done.Kind == CommandId.RgbMouse)
                    targets = targets with
                    {
                        Mouse = done.Color
                    };
                if (done.Kind is CommandId.RgbKeyboardPersist or CommandId.RgbKeyboardRestore)
                    targets = targets with
                    {
                        Keyboard = done.Color
                    };
                if (OpenRgbMachine.PcWritten(done.Kind, r.Summary) ||
                    done.Kind is CommandId.RgbPc or MaintenanceJobs.MsiBoard or MaintenanceJobs.MsiBoth)
                    targets = targets with
                    {
                        Pc = done.Color
                    };
                if (OpenRgbMachine.RamWritten(done.Kind, r.Summary) ||
                    done.Kind is MaintenanceJobs.MsiRam or MaintenanceJobs.MsiBoth ||
                    done.Kind == CommandId.RgbPc && r.Summary.StartsWith("MSI Center · MB и DRAM ·", StringComparison.Ordinal))
                    targets = targets with
                    {
                        Dram = done.Color
                    };
                a = a with
                {
                    DesiredRgb = targets == new RgbTargets() ? null : targets
                };
            }

            var mouseQueued = !RetiredJob(a, job) && ContinueMouse(a, job, done);
            Save(a);
            Changed?.Invoke();
            if (mouseQueued)
                Queued?.Invoke(id, false);
            return true;
        }
    }
}
