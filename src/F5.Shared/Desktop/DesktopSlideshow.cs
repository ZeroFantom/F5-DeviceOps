using System.Security.Cryptography;
using System.Text.Json.Serialization;

namespace F5.Shared;

/// <summary>Описывает последовательность JPEG без имён файлов и путей пользователя.
/// Кадры хранятся отдельно от профиля, на каждый экран приходится один поток.</summary>
public sealed record DesktopSlideshow(string Id, string Sha256, int[] Lengths, int IntervalMs, bool Shuffle, int Position)
{
    /// <summary>Максимальное число кадров в одном слайдшоу.</summary>
    public const int MaxFrames = 1000;

    /// <summary>Ограничение на весь поток одного слайдшоу после преобразования в JPEG.</summary>
    public const long MaxBytes = 512L * 1024 * 1024;

    /// <summary>Ожидаемая длина потока, вычисленная по границам кадров.</summary>
    [JsonIgnore]
    public long Bytes => Lengths.Sum(n => (long)n);

    /// <summary>Проверяет границы кадров и допустимые параметры показа для выбранного экрана.</summary>
    public bool Valid(string target) =>
        Guid.TryParseExact(Id, "N", out _) && Sha256 is { Length: 64 } && Sha256.All(Uri.IsHexDigit) &&
        Lengths is { Length: > 0 and <= MaxFrames } && Lengths.All(n => n is >= 32 and <= DesktopBackdrops.MaxBytes) &&
        Bytes <= MaxBytes && (target switch
        {
            "desktop" => IntervalMs > 0 && Position is >= 0 and <= 5,
            "lock" => IntervalMs == 0 && !Shuffle && Position == 0,
            _ => false
        });

    /// <summary>Упаковывает по одному проверенному кадру. При переполнении отклоняет весь набор.</summary>
    public static DesktopSlideshow Write(Stream output, string id, string target, IEnumerable<byte[]> frames,
        int intervalMs, bool shuffle, int position, CancellationToken token)
    {
        var lengths = new List<int>();
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        long total = 0;
        foreach (var frame in frames)
        {
            token.ThrowIfCancellationRequested();
            if (lengths.Count == MaxFrames || frame is not { Length: <= DesktopBackdrops.MaxBytes } ||
                (total += frame.Length) > MaxBytes || !DesktopAppearance.ValidBackground(new(target, frame)))
                throw new InvalidDataException();
            output.Write(frame);
            hash.AppendData(frame);
            lengths.Add(frame.Length);
        }
        var result = new DesktopSlideshow(id, Convert.ToHexString(hash.GetHashAndReset()), lengths.ToArray(),
            intervalMs, shuffle, position);
        return result.Valid(target) ? result : throw new InvalidDataException();
    }

    /// <summary>Читает по одному кадру из проверенного потока с начала файла.</summary>
    public IEnumerable<byte[]> Frames(Stream input, CancellationToken token)
    {
        input.Position = 0;
        foreach (int length in Lengths)
        {
            token.ThrowIfCancellationRequested();
            var bytes = new byte[length];
            input.ReadExactly(bytes);
            yield return bytes;
        }
    }

    /// <summary>Сверяет первый кадр с миниатюрой, проверяет каждый JPEG и хеш всего потока до изменения фона.</summary>
    public bool Verify(Stream input, string target, byte[] preview, CancellationToken token)
    {
        if (!Valid(target) || input.Length != Bytes) return false;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        bool first = true;
        foreach (var jpeg in Frames(input, token))
        {
            if (first && !jpeg.AsSpan().SequenceEqual(preview) || !DesktopAppearance.ValidBackground(new(target, jpeg)))
                return false;
            hash.AppendData(jpeg);
            first = false;
        }
        return string.Equals(Sha256, Convert.ToHexString(hash.GetHashAndReset()), StringComparison.OrdinalIgnoreCase);
    }
}
