using F5.Shared;
using System.Drawing;
using System.Drawing.Imaging;

namespace F5.AgentInternal;

/// <summary>Проверяет кодек PIDL и изолированное создание альбома без изменения реальных фонов станции.</summary>
internal static class SlideAlbumTests
{
    /// <summary>Отличает формат оболочки от обычного Base64, отвергает обрезанные PIDL и подмену путей.</summary>
    internal static void Run()
    {
        var computer = Convert.FromHexString("14001F50E04FD020EA3A6910A2D808002B30309D0000");
        const string serialized = "WAAFA8BUg/E0gouOpBhoYjAArADMdCAA";
        if (LockAlbumPath.Encode(computer) != serialized || !LockAlbumPath.Decode(serialized).SequenceEqual(computer))
            throw new InvalidDataException("Lock slideshow PIDL encoding");
        foreach (var invalid in new[] { serialized[..^1], serialized + "=", LockAlbumPath.Encode([9, 0, 1, 0, 0]), "AAAAAA" })
        {
            try { LockAlbumPath.Decode(invalid); }
            catch (InvalidDataException) { continue; }
            throw new InvalidDataException("Truncated lock slideshow PIDL");
        }

        const string root = "album";
        var first = Path.Combine(root, "0001.jpg");
        var second = Path.Combine(root, "0002.jpg");
        if (!SlideAlbum.Matches([root], root, 2) || !SlideAlbum.Matches([second, first], root, 2) ||
            SlideAlbum.Matches([first, first], root, 2) || SlideAlbum.Matches([first], root, 2))
            throw new InvalidDataException("Slideshow shell verification");

        if (!WindowsSlideCodec.Supports("RIFF1234WEBP"u8) || !WindowsSlideCodec.Supports("1234ftypheic"u8) ||
            WindowsSlideCodec.Supports("1234ftypmp42"u8) || WindowsSlideCodec.Supports("RIFF1234WAVE"u8))
            throw new InvalidDataException("WIC album types");
        if (OperatingSystem.IsWindows()) TestLocalAlbum();
        Console.WriteLine("PASS: lock slideshow PIDL, album integrity and frame selection");
    }

    /// <summary>Проверяет два альбома с одинаковыми именами, выбор отдельных кадров, повторное применение и обрыв записи.</summary>
    static void TestLocalAlbum()
    {
        var root = Directory.CreateTempSubdirectory("F5SlideTest");
        try
        {
            var a = root.CreateSubdirectory("A").FullName;
            var b = root.CreateSubdirectory("B").FullName;
            var first = Path.Combine(a, "slide.png");
            var second = Path.Combine(b, "slide.png");
            using (var image = new Bitmap(60, 30))
            {
                image.Save(first, ImageFormat.Png);
                image.Save(second, ImageFormat.Png);
                image.Save(Path.Combine(a, "other.png"), ImageFormat.Png);
            }
            using (var decoded = WindowsSlideCodec.Decode(File.ReadAllBytes(first), 60 * 30))
                if (decoded.Width != 60 || decoded.Height != 30) throw new InvalidDataException("WIC album frame");
            File.WriteAllText(Path.Combine(a, "private.txt"), "not an image");
            if (!StringComparer.OrdinalIgnoreCase.Equals(a, LockAlbumPath.Resolve(LockAlbumPath.Create(a))) ||
                SlideAlbum.Files(new([a, b]), true, default).Length != 3 ||
                !SlideAlbum.Files(new([second, first]), false, default).SequenceEqual([second, first]))
                throw new InvalidDataException("Slideshow sources");
            var jpeg = DesktopBackgroundCapture.FromFile(first)!;
            using var stream = new MemoryStream();
            var slides = DesktopSlideshow.Write(stream, Guid.NewGuid().ToString("N"), "desktop", [jpeg, jpeg], 60_000, true, 3, default);
            try
            {
                SlideAlbum.Materialize(root.FullName, false, slides, [jpeg], default);
                throw new Exception("Incomplete slideshow accepted");
            }
            catch (InvalidDataException) { }
            var directory = SlideAlbum.Materialize(root.FullName, false, slides, [jpeg, jpeg], default);
            if (Directory.GetFiles(directory).Length != 2 ||
                SlideAlbum.Materialize(root.FullName, false, slides, [jpeg, jpeg], default) != directory)
                throw new InvalidDataException("Slideshow staging");
        }
        finally { root.Delete(true); }
    }
}
