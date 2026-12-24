using System.Text.RegularExpressions;

namespace F5.Shared;

/// <summary>Единые правила для локальной очереди, пакетов Service и серверной истории Windows.</summary>
public static class RestartEvidenceRules
{
    /// <summary>Принимает краткое имя исполняемого файла без каталогов и параметров запуска.</summary>
    public static bool ProcessName(string name) =>
        Regex.IsMatch(name, @"\A[a-z0-9_.-]{1,128}\.exe\z", RegexOptions.CultureInvariant);

    /// <summary>Сверяет источник и номер события Windows, временной интервал и поля возможной причины перезагрузки.</summary>
    public static bool Valid(RestartEvidence? e, DateTimeOffset earliest, DateTimeOffset latest) =>
        e != null && e.RecordId > 0 && e.At >= earliest && e.At <= latest &&
        ((e.Provider, e.EventId)is ("Microsoft-Windows-Kernel-Power", 41) or ("User32", 1074) or ("EventLog", 6008) or
        ("Microsoft-Windows-WER-SystemErrorReporting", 1001)) && (e.Process == null ||
        e.EventId == 1074 && ProcessName(e.Process)) && (e.EventProcessId == null ||
        e.EventId == 1074 && e.EventProcessId > 0) &&
        (e.WmiClientPid == null ? e.WmiClientProcess == null : e.Process == "wmiprvse.exe" && e.WmiClientPid > 0 &&
        (e.WmiClientProcess == null || ProcessName(e.WmiClientProcess))) && (e.JobId == null ||
        e.EventId == 1074 && e.Process == "shutdown.exe" && Guid.TryParseExact(e.JobId, "N", out _)) &&
        (e.BugCheckCode == null || e.EventId == 41) && (e.ReasonCode == null ||
        e.EventId == 1074) && (e.BootAt is not { } boot ||
        boot != default && boot <= e.At && e.At - boot <= TimeSpan.FromDays(7));
    // The slow hardware probe and the fast event reader can deliver complementary fields
    // in either order. Never attach a Windows job comment to a different process.
    /// <summary>Объединяет дополнительные свидетельства одного события, сохраняя данные инициатора и клиента WMI.</summary>
    static RestartEvidence Combine(RestartEvidence first, RestartEvidence next)
    {
        var best = first.Process == null && next.Process != null || first.JobId == null && next.JobId != null ? next : first;
        var client = first.WmiClientPid != null ? first : next;
        if (client.WmiClientProcess == null && next.WmiClientPid == client.WmiClientPid)
            client = next;
        return best with
        {
            EventProcessId = first.EventProcessId ?? next.EventProcessId,
            WmiClientPid = best.Process == "wmiprvse.exe" ? client.WmiClientPid : null,
            WmiClientProcess = best.Process == "wmiprvse.exe" ? client.WmiClientProcess : null,
            BootAt = first.BootAt ?? next.BootAt,
            ReasonCode = first.ReasonCode ?? next.ReasonCode,
            BugCheckCode = first.BugCheckCode ?? next.BugCheckCode
        };
    }

    /// <summary>Отбрасывает устаревшие и некорректные записи, объединяет дубли и оставляет последние 500 событий.</summary>
    public static RestartEvidence[] Merge(IEnumerable<RestartEvidence> prior, IEnumerable<RestartEvidence> incoming,
        DateTimeOffset now)
    {
        var earliest = now.AddDays(-7);
        var latest = now.AddMinutes(2);
        return prior.Concat(incoming).Where(e => Valid(e, earliest, latest)).GroupBy(e =>
            (e.Provider, e.EventId, e.RecordId, e.At)).Select(group => group.Aggregate(Combine)).OrderByDescending(e =>
            e.At).ThenByDescending(e => e.RecordId).Take(500).ToArray();
    }
}
