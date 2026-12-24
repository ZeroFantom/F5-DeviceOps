using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;

/// <summary>Открывает консольный мастер только на локальном HTTP-адресе и только до настройки клуба.</summary>
internal sealed class InitializationWorker(
    InitializationGate gate,
    InitializationEndpoints endpoints,
    IServer server,
    bool desktop)
{
    /// <summary>Проверяет квитанцию установки и оставляет задачу зарегистрированной до остановки сервера.</summary>
    internal async Task RunAsync(CancellationToken ct)
    {
        if (gate.Damaged)
            Console.Error.WriteLine("Повреждена квитанция инициализации. Требуется локальное восстановление и перезапуск.");
        else if (!gate.Ready)
            await StartConsoleAsync(ct);
        await Task.Delay(Timeout.Infinite, ct);
    }

    /// <summary>Использует фактический адрес Kestrel. Графический хост открывает свой мастер самостоятельно.</summary>
    async Task StartConsoleAsync(CancellationToken ct)
    {
        var addresses = server.Features.Get<IServerAddressesFeature>()?.Addresses;
        var local = addresses?.Select(a => Uri.TryCreate(a, UriKind.Absolute, out var u) ? u : null).FirstOrDefault(u =>
            u is { IsLoopback: true, Scheme: "http" });
        if (local == null)
            Console.Error.WriteLine("Нет локального HTTP listener для мастера. Запустите F5 Server с обычной настройкой LAN HTTPS.");
        else if (!desktop)
            await InitializationConsole.Run(gate, endpoints, local, ct);
    }
}
