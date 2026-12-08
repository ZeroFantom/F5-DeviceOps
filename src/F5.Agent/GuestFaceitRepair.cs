using System.Diagnostics;
using System.Text.RegularExpressions;

namespace F5.AgentInternal;

/// <summary>Локальный сценарий восстановления FACEIT AC при сообщении об отсутствующих файлах.</summary>
/// <remarks>Не входит в MCP tools/list, не принимает команду от модели, не использует токен службы и не повышает права.</remarks>
internal static class GuestFaceitRepair
{
    internal const string ActionName = "faceit_missing_files_restart";
    internal const string Label = "Перезагрузить текущий ПК для восстановления FACEIT Anti-Cheat";
    private static readonly TimeSpan MatchTimeout = TimeSpan.FromMilliseconds(100);
    private static readonly Regex Brand = new(@"\b(?:faceit|фейсит|фэйсит|фейсайт|фэйсайт)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, MatchTimeout);
    private static readonly Regex Files = new(@"(?:файл\w*|\bfiles?\b)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, MatchTimeout);
    private static readonly Regex Missing = new(@"(?:не\s+(?:найден\w*|наход\w*|наш[её]л\w*|обнаружен\w*)|отсутств\w*|\bнет\b|\bmissing\b|\bnot\s+found\b|\bcannot\s+find\b|\bcan't\s+find\b|\bunable\s+to\s+(?:find|locate)\b)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, MatchTimeout);
    private static readonly Regex Exclude = new(@"^\s*(?:как|почему|зачем|что\s+будет|можно\s+ли|why|how|what\s+if)\b|\b(?:не\s+(?:надо|нужно|хочу|чинить|чини|исправляй)|без\s+перезагрузки|do\s+not|don't)\b|(?:\bне\s+отсутств\w*|\bне\s+не\s+найден\w*|\bне\s+missing\b|\bnot\s+missing\b)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, MatchTimeout);

    /// <summary>Распознаёт описание конкретной неисправности, а не произвольную просьбу перезапустить ПК.</summary>
    internal static bool MissingFiles(string text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > 1000) return false;
        try { return !Exclude.IsMatch(text) && Brand.IsMatch(text) && Files.IsMatch(text) && Missing.IsMatch(text); }
        catch (RegexMatchTimeoutException) { return false; }
    }

    private static ProcessStartInfo Command()
    {
        var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "shutdown.exe"))
        { UseShellExecute = false, CreateNoWindow = true };
        // /t 0 avoids implicit forced termination with a positive timeout; never /f, /fw or /m.
        foreach (var arg in new[] { "/r", "/t", "0", "/d", "p:4:1", "/c", "F5 DeviceOps: FACEIT AC repair" })
            info.ArgumentList.Add(arg);
        return info;
    }

    /// <summary>После подтверждения запрашивает штатную локальную перезагрузку с правами текущего пользователя.</summary>
    internal static async Task<GuestActionResult> Run(GuestAction action, Func<bool> allowed, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (action.Name != ActionName || action.Value != null || !OperatingSystem.IsWindows() || !allowed())
            return new(false, GuestMcp.Denied);
        try
        {
            // No retries: a timeout does not prove that Windows rejected the restart.
            ct.ThrowIfCancellationRequested();
            if (!allowed()) return new(false, GuestMcp.Denied);
            using var process = Process.Start(Command());
            if (process == null) return new(false, "Не удалось запросить перезагрузку. Обратитесь к администратору.");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            try { await process.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            { return new(false, "Результат запроса перезагрузки не подтверждён. Не повторяйте запрос, обратитесь к администратору."); }
            return process.ExitCode == 0
                ? new(true, "Запрос перезагрузки принят Windows. После запуска проверьте FACEIT AC; если ошибка осталась, обратитесь к администратору.")
                : new(false, "Windows не приняла запрос перезагрузки. Сохраните данные и обратитесь к администратору.");
        }
        catch (OperationCanceledException) { throw; }
        catch { return new(false, "Не удалось подтвердить перезагрузку. Обратитесь к администратору."); }
    }

    /// <summary>Проверяет распознавание и фиксированные параметры команды без запуска перезагрузки.</summary>
    internal static void SelfTest()
    {
        if (!MissingFiles("У меня не найдены файлы Faceit AC") || !MissingFiles("FACEIT AC missing files") ||
            !MissingFiles("Файлы античита фейсит отсутствуют") || MissingFiles("Почему файлы Faceit AC не найдены?") ||
            MissingFiles("Файлы Faceit AC не отсутствуют") || MissingFiles("FACEIT AC не запускается") ||
            MissingFiles("Не найдены файлы Steam"))
            throw new InvalidOperationException("FACEIT repair intent test failed.");
        var command = Command();
        if (!command.ArgumentList.SequenceEqual(new[] { "/r", "/t", "0", "/d", "p:4:1", "/c", "F5 DeviceOps: FACEIT AC repair" }) ||
            command.UseShellExecute || command.Verb.Length != 0)
            throw new InvalidOperationException("FACEIT restart command is not fixed.");
        var denied = Run(new GuestAction(ActionName,null,Label), () => false, CancellationToken.None).GetAwaiter().GetResult();
        if (denied.Ok) throw new InvalidOperationException("FACEIT restart without consent accepted.");
    }
}
