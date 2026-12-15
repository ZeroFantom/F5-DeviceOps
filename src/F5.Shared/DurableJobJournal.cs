using System.Text.Json;

namespace F5.Shared;

/// <summary>Персистентный маркер однократного исполнения изменяющей операции.</summary>
/// <remarks>Формат существующего JobResult сохранён. Не является распределённой транзакцией:
/// при потере маркера, удалении данных или новом ID гарантия не распространяется.</remarks>
public static class DurableJobJournal
{
    private static readonly JobResult Interrupted = new("failed", "Предыдущее выполнение прервано или не подтверждено. Проверьте компьютер вручную; повтор не выполнялся.");
    private static readonly JobResult Unavailable = new("failed", "Журнал задания недоступен. Новое исполнение не подтверждено; проверьте состояние ПК.");
    private static readonly JobResult ResultUncertain = new("failed", "Операция могла завершиться, но результат не сохранён. Не повторяйте её без ручной проверки.");

    private static JobResult ReadExisting(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length > 2 * 1024 * 1024) return Interrupted;
            var result = JsonSerializer.Deserialize<JobResult>(stream);
            return result is { State: "completed" or "failed" or "declined" or "cancelled", Summary: not null } ? result : Interrupted;
        }
        catch { return Interrupted; }
    }

    private static void WriteNew(string path, JobResult result)
    {
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        JsonSerializer.Serialize(stream, result);
        stream.Flush(true);
    }

    /// <summary>Создаёт и сбрасывает маркер на диск до первого вызова исполнителя; существующий ID не исполняется повторно.</summary>
    /// <param name="directory">Защищённый каталог журнала компонента.</param>
    /// <param name="id">Идентификатор задания в формате GUID N.</param>
    /// <param name="execute">Разрешённая операция; вызывается не более одного раза при сохранённом маркере.</param>
    /// <param name="beforeClaim">Дополнительная проверка срока или политики только для нового задания.</param>
    /// <returns>Сохранённый терминальный результат, отказ либо безопасный результат неопределённости; не доказательство отсутствия внешнего побочного эффекта.</returns>
    /// <remarks>При недоступности журнала операция не начинается. Не удаляйте маркер для повторного запуска.</remarks>
    public static async Task<JobResult> Run(string directory, string id, Func<Task<JobResult>> execute, Func<JobResult?>? beforeClaim = null)
    {
        if (!Guid.TryParseExact(id, "N", out var parsed) || id != parsed.ToString("N")) return new("declined", "Некорректный ID задания.");
        var path = Path.Combine(directory, id + ".json");
        try
        {
            Directory.CreateDirectory(directory);
            if (File.Exists(path)) return ReadExisting(path);
            if (beforeClaim?.Invoke() is {} denied) return denied;
            try { WriteNew(path, Interrupted); }
            catch (IOException) { return File.Exists(path) ? ReadExisting(path) : Unavailable; }
        }
        catch { return Unavailable; }

        JobResult result;
        try
        {
            result = await execute();
            if (result is not { State: "completed" or "failed" or "declined" or "cancelled", Summary: not null })
                result = ResultUncertain;
            else result = ResultRetry.Normalize(result);
        }
        catch (Exception e)
        {
            result = new("failed", "Операция не подтверждена: " + e.GetType().Name + ". Проверьте состояние ПК; автоматического повтора нет.");
        }

        // Unique temp file, flush before replacement. Never delete or overwrite the claim on a failed write.
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            WriteNew(temp, result);
            File.Move(temp, path, true);
            return result;
        }
        catch { return ResultUncertain; }
        finally { try { File.Delete(temp); } catch { } }
    }

    /// <summary>Проверяет восстановление результата, конкурентный запуск и отказ повреждённого маркера без реальных операций.</summary>
    public static async Task SelfTestAsync()
    {
        var root = Path.Combine(Path.GetTempPath(), "f5-job-journal-" + Guid.NewGuid().ToString("N"));
        try
        {
            var id = "abcdef0123456789abcdef0123456789";
            int calls = 0;
            var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var first = Run(root,id,async () =>
            {
                Interlocked.Increment(ref calls);
                entered.SetResult(true);
                await release.Task;
                return new("completed","result");
            });
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            try
            {
                var duplicate = await Run(root,id,() => { Interlocked.Increment(ref calls); return Task.FromResult(new JobResult("completed","wrong")); });
                if (duplicate.State != "failed" || calls != 1) throw new InvalidOperationException("Duplicate job executed.");
            }
            finally { release.TrySetResult(true); }
            var completed = await first;
            var restored = await Run(root,id,() => throw new InvalidOperationException("Completed job replayed"), () => new("declined","expired"));
            if (completed.State != "completed" || restored != completed || calls != 1)
                throw new InvalidOperationException("Durable result recovery failed.");

            foreach (var contents in new[] { "{", "null", "{\"State\":\"queued\",\"Summary\":\"invalid\"}" })
            {
                var broken = Guid.NewGuid().ToString("N");
                File.WriteAllText(Path.Combine(root,broken+".json"),contents);
                var result = await Run(root,broken,() => { calls++; return Task.FromResult(new JobResult("completed","wrong")); });
                if (result.State != "failed" || calls != 1) throw new InvalidOperationException("Corrupt journal replay.");
            }
            var cancelledId = Guid.NewGuid().ToString("N");
            var cancelled = new JobResult("cancelled","Fixture cancellation");
            if (await Run(root,cancelledId,() => Task.FromResult(cancelled)) != cancelled ||
                await Run(root,cancelledId,() => throw new InvalidOperationException("Cancelled job replayed")) != cancelled)
                throw new InvalidOperationException("Cancelled result recovery failed.");

            var missing = Guid.NewGuid().ToString("N");
            var blocked = Path.Combine(root,"blocked");
            File.WriteAllText(blocked,"not a directory");
            if ((await Run(blocked,missing,() => { calls++; return Task.FromResult(new JobResult("completed","wrong")); })).State != "failed" || calls != 1)
                throw new InvalidOperationException("Operation without durable journal.");

            // The same GUID must not acquire a second file on a case-sensitive filesystem.
            // Reject noncanonical IDs without migrating or deleting existing markers.
            var alias = id.ToUpperInvariant();
            if((await Run(root,alias,() => { calls++; return Task.FromResult(new JobResult("completed","wrong")); })).State != "declined" || calls != 1)
                throw new InvalidOperationException("Noncanonical job ID accepted.");

            var expired = Guid.NewGuid().ToString("N");
            if ((await Run(root,expired,() => { calls++; return Task.FromResult(new JobResult("completed","wrong")); }, () => new("declined","expired"))).State != "declined" ||
                File.Exists(Path.Combine(root,expired+".json")) || calls != 1)
                throw new InvalidOperationException("Expired operation accepted.");

            var uncertain = Guid.NewGuid().ToString("N");
            // Hold the original claim open without delete sharing while the final rename is attempted (Windows).
            if (OperatingSystem.IsWindows())
            {
                FileStream? held = null;
                try
                {
                    var failed = await Run(root,uncertain,() =>
                    {
                        held = new FileStream(Path.Combine(root,uncertain+".json"),FileMode.Open,FileAccess.Read,FileShare.Read);
                        return Task.FromResult(new JobResult("completed","unconfirmed"));
                    });
                    if (failed.State != "failed") throw new InvalidOperationException("Final journal write failure hidden.");
                }
                finally { held?.Dispose(); }
                if ((await Run(root,uncertain,() => { calls++; return Task.FromResult(new JobResult("completed","wrong")); })).State != "failed" || calls != 1)
                    throw new InvalidOperationException("Failed result write replayed.");
            }
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root,true); }
    }
}
