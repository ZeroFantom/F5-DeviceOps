using F5.Shared;

namespace F5.AgentInternal;

/// <summary>Ограничивает чтение выбранными источниками и публикует только целиком подготовленные локальные альбомы.</summary>
internal static class SlideAlbum
{
    const int MaxVisited = 50_000;
    const FileAttributes Unavailable = FileAttributes.ReparsePoint | FileAttributes.Offline;
    static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    static readonly HashSet<string> Pictures = new(Names)
    {
        ".jpg", ".jpeg", ".jpe", ".jfif", ".png", ".bmp", ".gif", ".tif", ".tiff",
        ".webp", ".heic", ".heif", ".jxr", ".avif"
    };

    /// <summary>Объясняет ограничение вместо молчаливого обрезания списка.</summary>
    internal static DesktopReadError TooMany() => new($"В слайдшоу больше {DesktopSlideshow.MaxFrames} изображений. Эталон не изменён.");

    /// <summary>Исключает корни дисков, каталоги других профилей и перенаправленные источники.</summary>
    static void CheckSource(string path)
    {
        if (!DesktopShortcutRepair.Local(path) || Path.GetDirectoryName(path) == null)
            throw new DesktopReadError("Выберите локальную папку слайдшоу на постоянном диске.");
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var users = Path.GetDirectoryName(profile);
        if (users != null && (Names.Equals(users, path) ||
            path.StartsWith(users + "\\", StringComparison.OrdinalIgnoreCase) &&
            !path.StartsWith(profile + "\\", StringComparison.OrdinalIgnoreCase) &&
            !path.StartsWith(Path.Combine(users, "Public") + "\\", StringComparison.OrdinalIgnoreCase)))
            throw new DesktopReadError("Для слайдшоу требуется папка текущего пользователя или общая папка.");
        if (!DesktopShortcutRepair.NoLinks(path) || (File.GetAttributes(path) & Unavailable) != 0)
            throw new DesktopReadError("Папка или кадр слайдшоу недоступны. Проверьте локальные файлы и отсутствие ссылок.");
    }

    /// <summary>Оставляет порядок явного выбора. Для альбомов перечисляет только изображения, без соседних файлов.</summary>
    internal static string[] Files(SlideSources source, bool lockScreen, CancellationToken token)
    {
        var seen = new HashSet<string>(Names);
        var files = new List<string>();
        var pending = new Stack<string>();
        int visited = 0;
        void Include(string path)
        {
            if (!seen.Add(path)) return;
            if (files.Count == DesktopSlideshow.MaxFrames) throw TooMany();
            files.Add(path);
        }
        foreach (var path in source.Paths)
        {
            token.ThrowIfCancellationRequested();
            CheckSource(path);
            if (Directory.Exists(path)) pending.Push(path);
            else if (!lockScreen && Pictures.Contains(Path.GetExtension(path))) Include(path);
            else throw new InvalidDataException();
        }
        while (pending.TryPop(out var folder))
        {
            if (!seen.Add(folder)) continue;
            CheckSource(folder);
            foreach (var item in new DirectoryInfo(folder).EnumerateFileSystemInfos())
            {
                token.ThrowIfCancellationRequested();
                if (++visited > MaxVisited) throw new DesktopReadError("Слишком большая папка слайдшоу. Выберите отдельную папку с изображениями.");
                var flags = item.Attributes;
                if ((flags & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue;
                if ((flags & FileAttributes.Directory) != 0)
                {
                    if (lockScreen) pending.Push(item.FullName);
                }
                else if (Pictures.Contains(item.Extension)) Include(item.FullName);
            }
        }
        if (files.Count == 0) throw new DesktopReadError("В выбранном слайдшоу нет доступных изображений. Эталон не изменён.");
        if (!source.Paths.All(File.Exists)) files.Sort(Names);
        return files.ToArray();
    }

    /// <summary>Кодирует по одному кадру с повторной проверкой пути и сеанса перед каждым чтением.</summary>
    internal static IEnumerable<byte[]> Frames(string[] files, CancellationToken token)
    {
        long total = 0;
        foreach (var path in files)
        {
            token.ThrowIfCancellationRequested();
            if (!DesktopShell.CommandReady()) throw new DesktopReadError("Сеанс Windows изменился. Передача слайдшоу остановлена.");
            CheckSource(path);
            var jpeg = DesktopBackgroundCapture.FromFile(path) ??
                throw new DesktopReadError("Не удалось прочитать все кадры слайдшоу. Проверьте формат и размер файлов.");
            if ((total += jpeg.Length) > DesktopSlideshow.MaxBytes)
                throw new DesktopReadError($"Размер слайдшоу превышает {DesktopSlideshow.MaxBytes / 1024 / 1024} МиБ. Эталон не изменён.");
            yield return jpeg;
        }
    }

    /// <summary>Проверяет результат оболочки, которая может вернуть папку или раскрытый набор её изображений.</summary>
    internal static bool Matches(string[] paths, string directory, int count) =>
        paths.Length == 1 && Names.Equals(Path.TrimEndingDirectorySeparator(paths[0]), directory) ||
        paths.Length == count && Enumerable.Range(1, count).Select(i => FramePath(directory, i)).ToHashSet(Names).SetEquals(paths);

    /// <summary>Формирует стабильные порядковые имена, в том числе для двух одинаковых кадров.</summary>
    static string FramePath(string directory, int number) => Path.Combine(directory, $"{number:D4}.jpg");

    /// <summary>Создаёт каталог только внутри проверенного локального хранилища.</summary>
    static string Child(string root, string name)
    {
        if (!DesktopShortcutRepair.NoLinks(root)) throw new IOException();
        var directory = Directory.CreateDirectory(Path.Combine(root, name)).FullName;
        if (!DesktopShortcutRepair.NoLinks(directory)) throw new IOException();
        return directory;
    }

    /// <summary>Предпочитает индексируемую папку локальных изображений для экрана блокировки. Не пишет в перенаправленные «Изображения».</summary>
    static string Storage(string folder, bool lockScreen)
    {
        if (lockScreen)
        {
            var pictures = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
            var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (Names.Equals(pictures, Path.Combine(profile, "Pictures")) && DesktopShortcutRepair.NoLinks(pictures))
                return Child(pictures, "F5 DeviceOps");
        }
        return Child(Child(folder, "desktop-images"), "slides");
    }

    /// <summary>Изолирует набор до завершения декодирования. Повторное применение не размножает файлы.</summary>
    internal static string Materialize(string folder, bool lockScreen, DesktopSlideshow slides, IEnumerable<byte[]> frames, CancellationToken token)
    {
        var root = Storage(folder, lockScreen);
        var directory = Path.Combine(root, slides.Sha256.ToUpperInvariant());
        bool reuse = Directory.Exists(directory);
        var stage = reuse ? directory : Child(root, Guid.NewGuid().ToString("N"));
        if (!DesktopShortcutRepair.NoLinks(stage)) throw new IOException();
        var created = new List<string>();
        try
        {
            int index = 0;
            foreach (var jpeg in frames)
            {
                token.ThrowIfCancellationRequested();
                if (index >= slides.Lengths.Length || jpeg.Length != slides.Lengths[index]) throw new InvalidDataException();
                var bytes = DesktopImages.Reencode(jpeg, false);
                var path = FramePath(stage, ++index);
                if (!DesktopShortcutRepair.NoLinks(stage)) throw new IOException();
                if (reuse)
                {
                    if (!DesktopShortcutRepair.NoLinks(path) || new FileInfo(path).Length != bytes.Length ||
                        !File.ReadAllBytes(path).AsSpan().SequenceEqual(bytes)) throw new InvalidDataException();
                    continue;
                }
                using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                created.Add(path);
                output.Write(bytes);
            }
            if (index != slides.Lengths.Length || Directory.EnumerateFileSystemEntries(stage).Take(index + 1).Count() != index)
                throw new InvalidDataException();
            token.ThrowIfCancellationRequested();
            if (!reuse) Directory.Move(stage, directory);
            return directory;
        }
        catch
        {
            if (!reuse && DesktopShortcutRepair.NoLinks(stage))
            {
                foreach (var path in created) if (DesktopShortcutRepair.NoLinks(path)) File.Delete(path);
                Directory.Delete(stage, false);
            }
            throw;
        }
    }
}
