namespace F5.Shared;

/// <summary>Доступная для передачи станция с идентификатором и отображаемым именем.</summary>
public record TransferPeer(string Id, string Name);

/// <summary>Предложение отправить файл на выбранный ПК с размером и ожидаемой контрольной суммой.</summary>
public record TransferOfferRequest(string Session, string TargetId, string Name, long Size, string Sha256);

/// <summary>Операция над передачей, связанная с административным сеансом.</summary>
public record TransferAction(string Session, string Id);

/// <summary>Часть файла, передаваемая отправителем с явным смещением в байтах.</summary>
public record TransferChunkRequest(string Session, string Id, long Offset, byte[] Data);

/// <summary>Запрос следующей части файла начиная с указанного смещения.</summary>
public record TransferReadRequest(string Session, string Id, long Offset);

/// <summary>Подтверждение получателя с контрольной суммой принятого файла.</summary>
public record TransferReceipt(string Session, string Id, string Sha256);

/// <summary>Состояние передачи, её участники, принятый объём и срок доступности.</summary>
public record TransferView(
    string Id,
    string SourceId,
    string SourceName,
    string TargetId,
    string TargetName,
    string Name,
    long Size,
    string Sha256,
    string State,
    long Uploaded,
    DateTimeOffset ExpiresAt);

/// <summary>Доступные получатели и текущие передачи, показанные в окне станции.</summary>
public record TransferList(TransferPeer[] Peers, TransferView[] Transfers);

/// <summary>Полученный фрагмент файла с начальной позицией в байтах.</summary>
public record TransferChunk(long Offset, byte[] Data);

/// <summary>Ограничения на размеры, идентификаторы и имена файлов для обмена между станциями.</summary>
public static class TransferPolicy
{
    /// <summary>Размер полной порции данных при передаче файла в байтах.</summary>
    public const int ChunkBytes = 128 * 1024;
    /// <summary>Максимальный размер пересылаемого файла в байтах.</summary>
    public const int MaxBytes = 16 * 1024 * 1024;

    /// <summary>Проверяет шестнадцатеричный формат контрольной суммы файла.</summary>
    public static bool Hash(string? s) => s is { Length: 64 } && s.All(Uri.IsHexDigit);

    /// <summary>Распознаёт идентификатор передачи в компактной записи GUID без дефисов.</summary>
    public static bool Id(string? s) => Guid.TryParseExact(s, "N", out _);

    /// <summary>Исключает пути, зарезервированные устройства Windows и имена с недопустимым окончанием.</summary>
    public static bool Name(string? s)
    {
        if (s is not { Length: >= 1 and <= 180 } || s is "." or ".." || s.EndsWith('.') || s.EndsWith(' ') || s.Any(ch =>
            char.IsControl(ch) || ch is '<' or '>' or ':' or '"' or '/' or '\\' or '|' or '?' or '*'))
            return false;
        var stem = s.Split('.')[0].TrimEnd().ToUpperInvariant();
        return stem is not ("CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$") && !(stem.Length == 4 &&
            (stem.StartsWith("COM", StringComparison.Ordinal) ||
            stem.StartsWith("LPT", StringComparison.Ordinal)) && "123456789¹²³".Contains(stem[3]));
    }
}
