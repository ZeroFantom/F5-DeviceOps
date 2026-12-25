using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace F5.AgentInternal;

/// <summary>Декодирует снимки, для которых нужны системные кодеки WIC. Источником служит ограниченный буфер без имени файла.</summary>
internal static class WindowsSlideCodec
{
    static readonly Guid ImagingFactory = new("CACAF262-9370-4615-A13B-9F5539DA4C0A");
    static readonly Guid Bgr24 = new("6FDDC324-4E03-4BFE-B185-3D77768DC90C");

    [ComImport, Guid("EC5EC8A9-C395-4314-9C77-54D7A935FF70"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IWICImagingFactory
    {
        void CreateDecoderFromFilename();
        void CreateDecoderFromStream(nint stream, nint vendor, uint metadataMode, out IWICBitmapDecoder decoder);
    }

    [ComImport, Guid("9EDDE9E7-8DEE-47EA-99DF-E6FAF2ED44BF"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IWICBitmapDecoder
    {
        void QueryCapability();
        void Initialize();
        void GetContainerFormat();
        void GetDecoderInfo();
        void CopyPalette();
        void GetMetadataQueryReader();
        void GetPreview();
        void GetColorContexts();
        void GetThumbnail();
        void GetFrameCount();
        void GetFrame(uint index, out IWICBitmapSource source);
    }

    [ComImport, Guid("00000120-A8F2-4877-BA0A-FD2B6645FB94"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IWICBitmapSource
    {
        void GetSize(out uint width, out uint height);
        void GetPixelFormat();
        void GetResolution();
        void CopyPalette();
        void CopyPixels(nint rectangle, uint stride, uint size, nint pixels);
    }

    [DllImport("shlwapi.dll", ExactSpelling = true)]
    static extern nint SHCreateMemStream([In] byte[] bytes, uint count);

    [DllImport("windowscodecs.dll", ExactSpelling = true, PreserveSig = false)]
    static extern void WICConvertBitmapSource(in Guid format, IWICBitmapSource source, out IWICBitmapSource converted);

    /// <summary>Допускает только WebP, JPEG XR и контейнеры изображений HEIF/AVIF с известными сигнатурами.</summary>
    internal static bool Supports(ReadOnlySpan<byte> data)
    {
        if (data.Length < 12) return false;
        if (data.StartsWith("RIFF"u8) && data[8..12].SequenceEqual("WEBP"u8)) return true;
        if (data.StartsWith(new byte[]{73,73,188,0})) return true;
        if (!data[4..8].SequenceEqual("ftyp"u8)) return false;
        return System.Text.Encoding.ASCII.GetString(data[8..12]) is "heic" or "heix" or "hevc" or "hevx" or "mif1" or "avif" or "avis";
    }

    /// <summary>Ограничивает число пикселей до выделения растра и нормализует первый кадр в RGB.</summary>
    internal static Bitmap Decode(byte[] bytes, long maxPixels)
    {
        var stream = SHCreateMemStream(bytes, (uint)bytes.Length);
        if (stream == 0) throw new InvalidDataException();
        IWICImagingFactory? factory = null;
        IWICBitmapDecoder? decoder = null;
        IWICBitmapSource? source = null, converted = null;
        Bitmap? image = null;
        try
        {
            factory = (IWICImagingFactory)Activator.CreateInstance(Type.GetTypeFromCLSID(ImagingFactory, true)!)!;
            factory.CreateDecoderFromStream(stream, 0, 0, out decoder);
            decoder.GetFrame(0, out source);
            source.GetSize(out var width, out var height);
            if (width == 0 || height == 0 || (ulong)width * height > (ulong)maxPixels) throw new InvalidDataException();
            WICConvertBitmapSource(in Bgr24, source, out converted);
            image = new Bitmap((int)width, (int)height, PixelFormat.Format24bppRgb);
            var pixels = image.LockBits(new Rectangle(0, 0, image.Width, image.Height), ImageLockMode.WriteOnly, image.PixelFormat);
            try { converted.CopyPixels(0, checked((uint)pixels.Stride), checked((uint)pixels.Stride * height), pixels.Scan0); }
            finally { image.UnlockBits(pixels); }
            return image;
        }
        catch
        {
            image?.Dispose();
            throw new DesktopReadError("Не удалось прочитать кадр слайдшоу. Проверьте кодеки Windows для HEIF, WebP и AVIF или используйте JPEG и PNG.");
        }
        finally
        {
            foreach (var value in new object?[] { converted, source, decoder, factory })
                if (value != null) Marshal.ReleaseComObject(value);
            Marshal.Release(stream);
        }
    }
}
