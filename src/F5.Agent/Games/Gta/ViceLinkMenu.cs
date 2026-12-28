using F5.Shared;
using System.Text;

namespace F5.AgentInternal;

/// <summary>Применяет только язык клиентского меню Vice Link в уже проверенном каталоге мода.</summary>
internal static partial class ViceLinkMenu
{
    const int MaxBytes = 256 * 1024;
    static ViceLinkMenuReport? last;

    /// <summary>Последняя попытка настройки в этом процессе. Игра и файлы при чтении статуса не опрашиваются.</summary>
    internal static ViceLinkMenuReport? Last => Volatile.Read(ref last);

    // A legacy server has no language field. A standard agent can also meet a localized server.
    static string? Select(string? requested, bool russian) => requested switch
    {
        "keep" => null,
        "en" or "ar" => requested,
        null or "ru" => russian ? "ru" : null,
        _ => throw new InvalidDataException("Неизвестный язык меню Vice Link.")
    };

    internal static void Apply(LocalGameFiles.Installation app, string? requested, Func<bool> allowed)
    {
        ApplySelection(requested, ViceLinkEdition.Russian, language =>
        {
            var folder = Path.Combine(ViceLinkPackage.Mods(app), "ViceLink");
            if (!LocalGameCache.LocalDirectory(folder)) throw new InvalidDataException();
            Publish(Path.Combine(folder, "mp.ini"), language, allowed);
        });
    }

    /// <summary>Успех означает совпадение проверенного файла с выбранным языком. При сбое сохраняем только код и передаём исключение вызывающему коду.</summary>
    static void ApplySelection(string? requested, bool russian, Action<string> publish)
    {
        var version = russian ? ViceLinkEdition.LocalizedVersion : ViceLinkEdition.StandardVersion;
        void Record(string status, string? language = null) =>
            Volatile.Write(ref last, new ViceLinkMenuReport(version, status, language, DateTimeOffset.UtcNow));

        try
        {
            if (Select(requested, russian) is not { } language)
            {
                if (requested == "ru") Record(ViceLinkMenuReport.Unsupported);
                return;
            }
            publish(language);
            Record(ViceLinkMenuReport.Written, language);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Record(ViceLinkMenuReport.Error);
            throw;
        }
    }

    /// <summary>Сохраняет байты комментариев, пробелы, BOM, переносы строк и одноимённые ключи других разделов.</summary>
    static string Edit(string ini, string language)
    {
        if (language is not ("ru" or "ar" or "en") || ini.Contains('\0')) throw new InvalidDataException();
        // Latin1 is one-to-one with the file bytes. All names and generated values here are ASCII.
        int offset = ini.StartsWith("\u00ef\u00bb\u00bf", StringComparison.Ordinal) ? 3 : 0;
        var newline = ini.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : ini.Contains('\n') ? "\n" : "\r\n";
        int header = -1, start = -1, end = -1;
        bool inMp = false;
        for (int pos = offset; pos < ini.Length;)
        {
            int boundary = ini.IndexOfAny(['\r', '\n'], pos);
            if (boundary < 0) boundary = ini.Length;
            int lineStart = pos;
            var raw = ini.AsSpan(lineStart, boundary - lineStart);
            pos = boundary + 1;
            var comment = raw.IndexOfAny(';', '#');
            if (comment >= 0) raw = raw[..comment];
            var line = raw.Trim(" \t");
            if (line.IsEmpty) continue;
            if (line[0] == '[')
            {
                if (line[^1] != ']') throw new InvalidDataException();
                inMp = line[1..^1].Trim().Equals("mp", StringComparison.OrdinalIgnoreCase);
                if (!inMp) continue;
                if (header >= 0) throw new InvalidDataException("Дублируется раздел [mp].");
                header = boundary;
                continue;
            }
            if (!inMp) continue;
            int separator = raw.IndexOf('=');
            if (separator < 0 || !raw[..separator].Trim(" \t").Equals("language", StringComparison.OrdinalIgnoreCase)) continue;
            if (start >= 0) throw new InvalidDataException("Дублируется язык меню.");
            var value = raw[(separator + 1)..].TrimStart(" \t");
            start = lineStart + raw.Length - value.Length;
            end = start + value.TrimEnd(" \t").Length;
        }
        if (start >= 0) return ini[..start] + language + ini[end..];
        if (header >= 0) return ini.Insert(header, newline + "language=" + language);
        var gap = ini.Length > offset && ini[^1] is not ('\r' or '\n') ? newline : "";
        return ini + gap + "[mp]" + newline + "language=" + language + newline;
    }

    static string? Read(string file)
    {
        try { _ = File.GetAttributes(file); }
        catch (FileNotFoundException) { return null; }
        LauncherWorkflow.RequireOrdinaryFile(file);
        using var stream = File.OpenRead(file);
        if (!LocalGameCache.SingleLink(stream.SafeFileHandle) || stream.Length > MaxBytes) throw new InvalidDataException();
        var bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        return Encoding.Latin1.GetString(bytes);
    }

    /// <summary>Не заменяет файл, если игра уже заняла станцию или настройки успели измениться. До сверки остаётся резерв.</summary>
    static void Publish(string file, string language, Func<bool> allowed)
    {
        if (!allowed()) throw new OperationCanceledException();
        var original = Read(file);
        var updated = Edit(original ?? "", language);
        if (original == updated) return;
        if (updated.Length > MaxBytes) throw new InvalidDataException();

        var temp = file + ".f5-" + Guid.NewGuid().ToString("N") + ".tmp";
        var backup = temp + ".bak";
        bool staged = false;
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                staged = true;
                stream.Write(Encoding.Latin1.GetBytes(updated));
                stream.Flush(true);
            }
            if (!allowed()) throw new OperationCanceledException();
            if (Read(temp) != updated || Read(file) != original) throw new IOException("Настройки Vice Link изменились.");
            if (original == null) File.Move(temp, file);
            else File.Replace(temp, file, backup);
            staged = false;

            // A failed readback leaves the backup intact. Never overwrite a concurrent client's changes.
            if (Read(file) != updated) throw new IOException("Меню Vice Link не подтверждено.");
            if (original == null) return;
            if (Read(backup) != original)
            {
                if (allowed() && Read(file) == updated) File.Replace(backup, file, null);
                throw new IOException("Настройки Vice Link изменились при записи.");
            }
            File.Delete(backup);
        }
        finally
        {
            if (staged) File.Delete(temp);
        }
    }
}
