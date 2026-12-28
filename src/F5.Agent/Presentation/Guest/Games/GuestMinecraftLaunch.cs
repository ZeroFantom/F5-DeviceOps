using F5.Shared;

namespace F5.AgentInternal;

/// <summary>Открывает проверенный пускатель по действию гостя. Не передаёт адрес, ник или пароль комнаты процессу.</summary>
internal static class GuestMinecraftLaunch
{
    internal static async Task<GuestActionResult> Open(Func<bool> allowed)
    {
        try
        {
            var code = await Task.Run(() => Automation.Program.RunTLauncher(TLauncherMaintenance.Open, allowed, CancellationToken.None));
            if (!allowed()) return new(false, "Сеанс изменился. Откройте комнату заново.");
            if (TLauncherMaintenance.Receipt(TLauncherMaintenance.Open, code) is { } message)
                return new(true, message + " Выберите версию комнаты в лаунчере.");
            return new(false, DesktopApps.Explain(code) ?? "Открытие TLauncher не подтверждено.");
        }
        catch (OperationCanceledException) { return new(false, "Запуск отменён. Проверьте текущий сеанс."); }
        catch (Exception e) when (e is not OutOfMemoryException) { return new(false, "Не удалось открыть TLauncher. Обратитесь к администратору."); }
    }
}
