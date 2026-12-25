using F5.Shared;
using System.Net.Http.Json;

namespace F5.AgentInternal;

internal sealed partial class LocalWindow
{
    /// <summary>Передаёт один поток привязанными к заданию блоками. Папки и два экрана передаются отдельно.</summary>
    async Task UploadDesktopStream(DesktopTask job, Stream input, string? screen, CancellationToken ct)
    {
        input.Position = 0;
        while (input.Position < input.Length)
        {
            ContinueTransfer(job, ct);
            var buffer = new byte[(int)Math.Min(DesktopFolderArchive.ChunkBytes, input.Length - input.Position)];
            var chunk = new DesktopArchiveChunk(job.Id, input.Position, buffer, screen);
            await input.ReadExactlyAsync(buffer, ct);
            using var sent = await Send(HttpMethod.Post, "desktop/archive/upload", chunk);
            if (!sent.IsSuccessStatusCode)
                throw new DesktopReadError("Сервер отклонил часть архива. Предыдущий эталон сохранён.");
        }
    }

    /// <summary>Проверяет назначение, смещение и размер каждого блока до записи на диск.</summary>
    async Task DownloadDesktopStream(DesktopTask job, Stream output, long bytes, string? screen, CancellationToken ct)
    {
        while (output.Position < bytes)
        {
            ContinueTransfer(job, ct);
            var request = new DesktopArchiveChunk(job.Id, output.Position, Screen: screen);
            using var response = await Send(HttpMethod.Post, "desktop/archive/read", request);
            if (!response.IsSuccessStatusCode ||
                await response.Content.ReadFromJsonAsync<DesktopArchiveChunk>(cancellationToken: ct) is not { Data: not null } chunk ||
                chunk.JobId != job.Id || chunk.Offset != output.Position || chunk.Screen != screen ||
                chunk.Data.Length != Math.Min(DesktopFolderArchive.ChunkBytes, bytes - output.Position))
                throw new DesktopReadError("Не удалось получить все части эталона. Изменения не внесены.");
            await output.WriteAsync(chunk.Data, ct);
        }
        ContinueTransfer(job, ct);
    }

    /// <summary>Собирает полный набор кадров во временном файле, который удаляется при закрытии дескриптора.</summary>
    async Task<DesktopSlideshow> UploadDesktopSlides(DesktopTask job, string screen, IEnumerable<byte[]> frames,
        int intervalMs, bool shuffle, int position, CancellationToken ct)
    {
        ContinueTransfer(job, ct);
        try
        {
            using var stream = TemporaryDesktopStream();
            var slides = DesktopSlideshow.Write(stream, job.Id, screen, frames, intervalMs, shuffle, position, ct);
            await UploadDesktopStream(job, stream, screen, ct);
            return slides;
        }
        catch (InvalidDataException)
        {
            throw new DesktopReadError($"Проверьте формат и размер слайдшоу. На один экран разрешено до {DesktopSlideshow.MaxFrames} кадров и {DesktopSlideshow.MaxBytes / 1024 / 1024} МиБ. Предыдущий эталон сохранён.");
        }
        catch (Exception ex) when (ex is not DesktopReadError && ex is IOException or HttpRequestException or UnauthorizedAccessException)
        {
            throw new DesktopReadError("Не удалось передать слайдшоу целиком. Проверьте доступ к файлам, место на диске и связь с сервером. Предыдущий эталон сохранён.");
        }
    }

    /// <summary>Применяет слайдшоу только после полной проверки потока. Неполная загрузка не меняет фон.</summary>
    async Task<DesktopTaskResult> ApplyDesktopSlides(DesktopTask job, CancellationToken ct)
    {
        if (job.Background is not { Slideshow: { } slides } bg || !DesktopAppearance.ValidBackground(bg))
            throw new DesktopReadError("Неверное описание слайдшоу.");
        using var stream = TemporaryDesktopStream();
        await DownloadDesktopStream(job, stream, slides.Bytes, bg.Target, ct);
        if (!slides.Verify(stream, bg.Target, bg.Jpeg, ct))
            throw new DesktopReadError("Слайдшоу не прошло проверку целостности. Фон не изменён.");
        ContinueTransfer(job, ct);
        return await DesktopImages.ApplySlideshow(job, folder, slides.Frames(stream, ct), ct);
    }

    /// <summary>Не допускает открытия непроверенных кадров другими процессами во время передачи.</summary>
    FileStream TemporaryDesktopStream() => new(NewArchiveFile(), FileMode.CreateNew, FileAccess.ReadWrite,
        FileShare.None, 65536, FileOptions.DeleteOnClose | FileOptions.SequentialScan);
}
