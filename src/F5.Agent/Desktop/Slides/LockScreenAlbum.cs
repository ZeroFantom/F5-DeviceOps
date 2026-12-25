using Microsoft.Win32;
using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;

namespace F5.AgentInternal;

/// <summary>Преобразует формат SlideshowDirectoryPathN. Windows сохраняет длину и PIDL шестибитными группами, младшие биты первыми.</summary>
internal static class LockAlbumPath
{
    const string Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/";
    const int PrefixLength = 2;

    [DllImport("shell32.dll", ExactSpelling = true)]
    static extern uint ILGetSize(nint pidl);

    [DllImport("shell32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    static extern bool SHGetPathFromIDListEx([In] byte[] pidl, StringBuilder path, uint length, uint flags);

    /// <summary>Проверяет границы каждого идентификатора до передачи сохранённого значения оболочке.</summary>
    internal static byte[] Decode(string value)
    {
        if (value.Length is < 6 or > 87383 || value.Length % 4 == 1) throw new InvalidDataException();
        var stream = new byte[value.Length * 6 / 8];
        int bits = 0, pending = 0, next = 0;
        foreach (var ch in value)
        {
            int digit = Alphabet.IndexOf(ch);
            if (digit < 0) throw new InvalidDataException();
            pending |= digit << bits;
            bits += 6;
            if (bits < 8) continue;
            stream[next++] = (byte)pending;
            pending >>= 8;
            bits -= 8;
        }
        if (pending != 0 || BinaryPrimitives.ReadUInt16LittleEndian(stream) != stream.Length - PrefixLength)
            throw new InvalidDataException();
        int end = stream.Length - sizeof(ushort);
        for (int i = PrefixLength; i <= end;)
        {
            int size = BinaryPrimitives.ReadUInt16LittleEndian(stream.AsSpan(i));
            if (i == end && size == 0 && i > PrefixLength) return stream[PrefixLength..];
            if (size < 3) break;
            i += size;
        }
        throw new InvalidDataException();
    }

    /// <summary>Кодирует локальный PIDL вместе с двухбайтной длиной, без дополнения знаками равенства.</summary>
    internal static string Encode(byte[] pidl)
    {
        var stream = new byte[PrefixLength + pidl.Length];
        BinaryPrimitives.WriteUInt16LittleEndian(stream, checked((ushort)pidl.Length));
        pidl.CopyTo(stream, PrefixLength);
        var text = new StringBuilder((stream.Length * 8 + 5) / 6);
        int bits = 0, pending = 0;
        foreach (var b in stream)
        {
            pending |= b << bits;
            bits += 8;
            while (bits >= 6)
            {
                text.Append(Alphabet[pending & 63]);
                pending >>= 6;
                bits -= 6;
            }
        }
        if (bits > 0) text.Append(Alphabet[pending]);
        return text.ToString();
    }

    /// <summary>Получает путь к каталогу этой станции. Виртуальные папки не используются как пути к файлам.</summary>
    internal static string Resolve(string value)
    {
        if (Path.IsPathFullyQualified(value)) return value;
        var path = new StringBuilder(32768);
        if (!SHGetPathFromIDListEx(Decode(value), path, (uint)path.Capacity, 0) || path.Length == 0)
            throw new InvalidDataException();
        return path.ToString();
    }

    /// <summary>Создаёт новый идентификатор на принимающей станции вместо копирования пути с эталона.</summary>
    internal static string Create(string folder) => WindowsWallpaper.WithPidl(folder, id =>
    {
        var bytes = new byte[checked((ushort)ILGetSize(id))];
        Marshal.Copy(id, bytes, 0, bytes.Length);
        return Encode(bytes);
    });
}

/// <summary>Работает только с параметрами показа для вошедшего пользователя, не меняет политики или файлы SystemData.</summary>
internal static class LockScreenAlbum
{
    const string UserSettings = @"Software\Microsoft\Windows\CurrentVersion\Lock Screen";
    const string ContentSettings = @"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager";
    const string Restriction = @"SOFTWARE\Policies\Microsoft\Windows\Personalization";
    const string Enabled = "SlideshowEnabled";
    const string CameraRoll = "SlideshowIncludeCameraRoll";
    const string Optimize = "SlideshowOptimizePhotoSelection";
    const string FolderPrefix = "SlideshowDirectoryPath";
    const string Spotlight = "RotatingLockScreenEnabled";

    [DllImport("shell32.dll", ExactSpelling = true, PreserveSig = false)]
    static extern void SHGetKnownFolderPath(ref Guid folderId, uint flags, nint token, [MarshalAs(UnmanagedType.LPWStr)] out string path);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern nint SendMessageTimeout(nint window, uint message, nint wp, string settings, uint flags, uint timeout, out nuint result);

    /// <summary>Возвращает только нумерованные источники слайдшоу, включая дополнительные папки.</summary>
    static string[] Names(RegistryKey key) => key.GetValueNames()
        .Where(name => name.StartsWith(FolderPrefix, StringComparison.OrdinalIgnoreCase) &&
            name.Length > FolderPrefix.Length && name[FolderPrefix.Length..].All(char.IsAsciiDigit))
        .OrderBy(name => name.Length).ThenBy(name => name, StringComparer.OrdinalIgnoreCase).ToArray();

    /// <summary>Читает все выбранные каталоги, включая папку камеры только при её явном включении.</summary>
    internal static SlideSources? Read()
    {
        using var key = Registry.CurrentUser.OpenSubKey(UserSettings);
        if (key?.GetValue(Enabled) is not 1) return null;
        var folders = new List<string>();
        foreach (var name in Names(key))
        {
            if (key.GetValue(name) is not string value) throw new InvalidDataException();
            if (value.Length > 0) folders.Add(LockAlbumPath.Resolve(value));
        }
        if (key.GetValue(CameraRoll) is 1)
        {
            var id = new Guid("AB5FB87B-7CE2-4F83-915D-550846C9537B");
            SHGetKnownFolderPath(ref id, 0, 0, out var path);
            folders.Add(path);
        }
        if (folders.Count == 0) throw new InvalidDataException();
        return new(folders.ToArray());
    }

    /// <summary>Проверяет политики до изменения параметров. Глобальные ограничения не переопределяются.</summary>
    static void CheckPolicy()
    {
        foreach (var hive in new[] { Registry.LocalMachine, Registry.CurrentUser })
        {
            using var rules = hive.OpenSubKey(Restriction);
            if (rules?.GetValue("NoLockScreenSlideshow") is 1 || rules?.GetValue("NoChangingLockScreen") is 1 ||
                rules?.GetValue("NoLockScreen") is 1)
                throw new DesktopReadError("Слайдшоу экрана блокировки запрещено политикой Windows.");
        }
    }

    /// <summary>Уведомляет оболочку об изменении персонализации без открытия окна параметров.</summary>
    static void Notify() => SendMessageTimeout(0xffff, 0x001a, 0, UserSettings, 2, 300, out _);

    /// <summary>Отключает старый показ только после успешной установки отдельной картинки WinRT.</summary>
    internal static void AfterStaticImage()
    {
        using var key = Registry.CurrentUser.OpenSubKey(UserSettings, true);
        if (key?.GetValue(Enabled) is not 1) return;
        key.SetValue(Enabled, 0, RegistryValueKind.DWord);
        Notify();
    }

    /// <summary>Назначает один локальный каталог всех кадров. При ошибке возвращает изменённые значения пользователя.</summary>
    internal static void Apply(string directory)
    {
        CheckPolicy();
        var encoded = LockAlbumPath.Create(directory);
        if (!StringComparer.OrdinalIgnoreCase.Equals(LockAlbumPath.Resolve(encoded), directory))
            throw new InvalidDataException();

        using var key = Registry.CurrentUser.CreateSubKey(UserSettings);
        using var content = Registry.CurrentUser.CreateSubKey(ContentSettings);
        var undo = new Stack<Action>();
        void Set(RegistryKey owner, string name, object? value)
        {
            var before = owner.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            if (Equals(before, value)) return;
            var kind = before == null ? RegistryValueKind.None : owner.GetValueKind(name);
            undo.Push(() =>
            {
                if (before == null) owner.DeleteValue(name, false);
                else owner.SetValue(name, before, kind);
            });
            if (value == null) owner.DeleteValue(name, false);
            else owner.SetValue(name, value);
        }
        try
        {
            Set(key, Enabled, 0);
            Set(content, Spotlight, 0);
            Set(key, CameraRoll, 0);
            Set(key, Optimize, 0);
            foreach (var name in Names(key)) Set(key, name, null);
            Set(key, FolderPrefix + "1", encoded);
            Set(key, Enabled, 1);
            Notify();
            if (Read()?.Paths is not [var album] || !StringComparer.OrdinalIgnoreCase.Equals(directory, album) ||
                content.GetValue(Spotlight) is not 0)
                throw new InvalidDataException();
        }
        catch
        {
            bool restored = true;
            while (undo.TryPop(out var restore))
            {
                try { restore(); }
                catch (Exception) { restored = false; }
            }
            Notify();
            if (!restored) throw new DesktopReadError("Проверьте параметры экрана блокировки. Windows не восстановила все исходные настройки.");
            throw;
        }
    }
}
