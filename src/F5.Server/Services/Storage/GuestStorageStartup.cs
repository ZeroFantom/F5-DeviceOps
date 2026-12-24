/// <summary>Готовит хранилище действующего клуба после открытия HTTP, чтобы отключённый NAS не задерживал запуск.</summary>
internal sealed class GuestStorageStartup(
    InitializationGate gate,
    ServerInitialization initialization,
    ClubStorage storage,
    ILogger logger)
{
    /// <summary>Привязывает подготовку к запуску сервера и отмене при остановке.</summary>
    internal void Register(IHostApplicationLifetime lifetime)
    {
        lifetime.ApplicationStarted.Register(() =>
        {
            _ = Task.Run(() => PrepareAsync(lifetime.ApplicationStopping));
        });
    }

    /// <summary>Проверяет назначенный том. Недоступность одного хранилища не останавливает обслуживание станций.</summary>
    async Task PrepareAsync(CancellationToken ct)
    {
        try
        {
            if (gate.Ready && initialization.Read()?.Club is { } club)
                await storage.PrepareGuestStorage(club, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or
            System.Security.Cryptography.CryptographicException or System.ComponentModel.Win32Exception or
            System.Text.Json.JsonException)
        {
            logger.LogWarning("Не удалось подготовить хранилище для гостевых сохранений GTA 6.");
        }
    }
}
