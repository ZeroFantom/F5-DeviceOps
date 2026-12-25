using F5.Shared;
using System.Runtime.InteropServices;

namespace F5.AgentInternal;

/// <summary>Локальные источники выбранного альбома. Имена файлов никогда не покидают станцию.</summary>
internal sealed record SlideSources(string[] Paths, int IntervalMs = 0, bool Shuffle = false, int Position = 0);

/// <summary>Получает и назначает выбранный альбом через IDesktopWallpaper в STA текущего пользователя.</summary>
internal static class WindowsWallpaper
{
    const int SlideshowConfigured = 2;
    const int ShuffleImages = 1;
    const uint FileSystemPath = 0x80058000;
    static readonly Guid WallpaperClass = new("C2CF3110-460E-4FC1-B9D0-8A1C0C9CC4BD");

    // Unused entries are retained in vtable order. COM failures become exceptions.
    [ComImport, Guid("B92B56A9-8B55-4E14-9A89-0199BBB6F93B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDesktopWallpaper
    {
        void SetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string? monitor, [MarshalAs(UnmanagedType.LPWStr)] string path);
        void GetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string? monitor, [MarshalAs(UnmanagedType.LPWStr)] out string path);
        void GetMonitorDevicePathAt(uint index, [MarshalAs(UnmanagedType.LPWStr)] out string path);
        void GetMonitorDevicePathCount(out uint count);
        void GetMonitorRect();
        void SetBackgroundColor();
        void GetBackgroundColor();
        void SetPosition(int position);
        void GetPosition(out int position);
        void SetSlideshow(IShellItemArray items);
        void GetSlideshow(out IShellItemArray items);
        void SetSlideshowOptions(int options, uint tick);
        void GetSlideshowOptions(out int options, out uint tick);
        void AdvanceSlideshow();
        void GetStatus(out int status);
    }

    [ComImport, Guid("B63EA76D-1F85-456F-A19C-48159EFA858B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItemArray
    {
        void BindToHandler();
        void GetPropertyStore();
        void GetPropertyDescriptionList();
        void GetAttributes();
        void GetCount(out uint count);
        void GetItemAt(uint index, out IShellItem item);
    }

    [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItem
    {
        void BindToHandler();
        void GetParent();
        void GetDisplayName(uint kind, [MarshalAs(UnmanagedType.LPWStr)] out string path);
    }

    [DllImport("shell32.dll", ExactSpelling = true, PreserveSig = false)]
    static extern void SHParseDisplayName([MarshalAs(UnmanagedType.LPWStr)] string path, nint context, out nint pidl, uint flags, nint attributes);

    [DllImport("shell32.dll", ExactSpelling = true, PreserveSig = false)]
    static extern void SHCreateShellItemArrayFromIDLists(uint count, [In] nint[] pidls, out IShellItemArray items);

    /// <summary>Преобразует локальный путь в PIDL оболочки и гарантированно освобождает память после использования.</summary>
    internal static T WithPidl<T>(string path, Func<nint, T> convert)
    {
        if (!DesktopShortcutRepair.NoLinks(path)) throw new InvalidDataException();
        SHParseDisplayName(path, 0, out var id, 0, 0);
        if (id == 0) throw new InvalidDataException();
        try { return convert(id); }
        finally { Marshal.FreeCoTaskMem(id); }
    }

    /// <summary>Ограничивает время жизни COM-объекта текущим вызовом на потоке STA.</summary>
    static T OnShell<T>(Func<IDesktopWallpaper, T> action)
    {
        var shell = (IDesktopWallpaper)Activator.CreateInstance(Type.GetTypeFromCLSID(WallpaperClass, true)!)!;
        try { return action(shell); }
        finally { Marshal.ReleaseComObject(shell); }
    }

    /// <summary>Отличает настроенное, но приостановленное слайдшоу от статической картинки.</summary>
    static bool Configured(IDesktopWallpaper shell)
    {
        shell.GetStatus(out var state);
        return (state & SlideshowConfigured) != 0;
    }

    /// <summary>Получает именно выбор пользователя, которым может быть папка или список отдельных файлов.</summary>
    static SlideSources? Inspect(IDesktopWallpaper shell)
    {
        if (!Configured(shell)) return null;
        shell.GetSlideshowOptions(out var options, out var tick);
        shell.GetPosition(out var position);
        shell.GetSlideshow(out var items);
        try
        {
            items.GetCount(out var count);
            if (count > DesktopSlideshow.MaxFrames) throw SlideAlbum.TooMany();
            if (count == 0) throw new InvalidDataException();
            var paths = new string[count];
            for (uint index = 0; index < count; index++)
            {
                items.GetItemAt(index, out var item);
                try { item.GetDisplayName(FileSystemPath, out paths[index]); }
                finally { Marshal.ReleaseComObject(item); }
            }
            return new(paths, checked((int)tick), (options & ShuffleImages) != 0, position);
        }
        finally { Marshal.ReleaseComObject(items); }
    }

    /// <summary>Считывает состав альбома и параметры показа до открытия исходных картинок.</summary>
    internal static SlideSources? Read() => OnShell(Inspect);

    /// <summary>Применяет закрытый набор файлов и проверяет, что оболочка выбрала его с заданными параметрами.</summary>
    internal static void Apply(string directory, DesktopSlideshow slides) => OnShell(shell =>
    {
        var items = WithPidl(directory, id =>
        {
            SHCreateShellItemArrayFromIDLists(1, [id], out var album);
            return album;
        });
        IShellItemArray? previous = null;
        try
        {
            shell.GetPosition(out var oldPosition);
            shell.GetSlideshowOptions(out var oldOptions, out var oldTick);
            var pictures = new List<(string Monitor, string Path)>();
            if (Configured(shell)) shell.GetSlideshow(out previous);
            else
            {
                shell.GetMonitorDevicePathCount(out var count);
                for (uint i = 0; i < count; i++)
                {
                    shell.GetMonitorDevicePathAt(i, out var monitor);
                    shell.GetWallpaper(monitor, out var path);
                    pictures.Add((monitor, path));
                }
            }

            shell.SetSlideshow(items);
            try
            {
                shell.SetSlideshowOptions(slides.Shuffle ? ShuffleImages : 0, checked((uint)slides.IntervalMs));
                shell.SetPosition(slides.Position);
                var actual = Inspect(shell);
                if (actual == null || actual.IntervalMs != slides.IntervalMs || actual.Shuffle != slides.Shuffle ||
                    actual.Position != slides.Position || !SlideAlbum.Matches(actual.Paths, directory, slides.Lengths.Length))
                    throw new InvalidDataException();
            }
            catch
            {
                if (previous != null) shell.SetSlideshow(previous);
                else foreach (var picture in pictures) shell.SetWallpaper(picture.Monitor, picture.Path);
                shell.SetSlideshowOptions(oldOptions, oldTick);
                shell.SetPosition(oldPosition);
                throw;
            }
            return true;
        }
        finally
        {
            if (previous != null) Marshal.ReleaseComObject(previous);
            Marshal.ReleaseComObject(items);
        }
    });
}
