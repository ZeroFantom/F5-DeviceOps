using F5.Shared;
using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Principal;
using System.ComponentModel;

namespace F5.AgentInternal;

/// <summary>Проверяет пригодность существующего клиента для обычного сценария. Сам агент не завершает повышенные процессы.</summary>
internal static class ClientPreparation
{
    /// <summary>Разрешённая диагностика для статуса станции и короткого ответа агенту обновления G HUB.</summary>
    internal sealed class Failure(string code, string message) : InvalidOperationException(message)
    {
        internal string Code { get; } = code;
    }

    /// <summary>Возвращает только признак конфликта. Проверку пути, владельца и подписи служба проводит независимо.</summary>
    static bool Conflict(string key)
    {
        using var self = Process.GetCurrentProcess();
        bool found = false;
        foreach (var name in ManagedClientIdentity.WindowsFor(key).Concat(ManagedClientIdentity.TrayFor(key)))
        {
            bool tray = ManagedClientIdentity.TrayFor(key).Contains(name);
            if (tray && found) return false;
            var candidates = Process.GetProcessesByName(name);
            try
            {
                foreach (var p in candidates)
                {
                    if (p.SessionId != self.SessionId) continue;
                    try
                    {
                        if (p.HasExited) continue;
                        if (!tray) found = true;
                        if (Automation.FreeWindowPolicy.Allowed(p) || UnsplitConsole.Matches(p)) continue;
                        return true;
                    }
                    catch (Win32Exception) { return true; } // Service can inspect a protected client.
                    catch (InvalidOperationException) { /* Process exited during enumeration. */ }
                }
            }
            finally { foreach (var p in candidates) p.Dispose(); }
        }
        return false;
    }

    /// <summary>Запрашивает проверку по одноразовому идентификатору задания без имени файла, аргументов или PID.</summary>
    internal static Task Before(string id, string key, Func<bool> allowed, CancellationToken ct)
    {
        void Check()
        {
            ct.ThrowIfCancellationRequested();
            if (!allowed() || !Automation.Program.DesktopReady()) throw new OperationCanceledException();
        }
        return Resolve(() => Conflict(key), () => Send(id, Check, ct), Check);
    }

    /// <summary>Ни один сценарий не получает вторую попытку перезапуска при повторном конфликте.</summary>
    static async Task Resolve(Func<bool> conflict, Func<Task> prepare, Action check)
    {
        check();
        if (!conflict()) return;
        await prepare();
        check();
        if (conflict())
            throw new Failure("hub-session","У клиента снова несовместимые права. Повторного перезапуска не будет.");
    }

    /// <summary>Обращается только к установленной службе через текущий канал агента.</summary>
    static async Task Send(string id, Action Check, CancellationToken ct)
    {
        // An unsplit, elevated tray is only permitted to use a matching client, never to launch a replacement.
        if (!GuestUiAutomation.GuestDesktop())
            throw new Failure("hub-session", "Для исправления прав клиента нужен обычный Agent в сеансе пользователя Windows.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(27));
        await using var pipe = new NamedPipeClientStream(".", LocalTransport.PipeName,
            PipeAccessRights.ReadWrite | PipeAccessRights.Synchronize, PipeOptions.Asynchronous,
            TokenImpersonationLevel.Identification, HandleInheritability.None);
        try
        {
            await pipe.ConnectAsync(2500, timeout.Token);
            Check();
            await LocalTransport.Write(pipe, new LocalAgentRequest("", "", "PREPARE", "application", id), timeout.Token);
            var reply = await LocalTransport.Read<LocalAgentReply>(pipe, timeout.Token);
            Check();
            if (reply.Status != 200)
                throw reply.Body switch
                {
                    "installer" => new Failure("hub-installer","Идёт установка или обновление приложения. Повторите после завершения."),
                    "unverified" => new Failure("unverified","Не подтверждены путь, подпись или владелец приложения. Закрытие запрещено."),
                    "busy" => new Failure("hub-busy","Рабочий стол занят или запрос отозван. Повторного закрытия не будет."),
                    "returned" => new Failure("hub-session","Клиент перезапустился или остался в трее. Проверьте права клиента и Agent."),
                    "changed" => new Failure("changed","Во время подготовки изменился процесс или сеанс Windows. Проверьте активное окно."),
                    _ when reply.Status == 403 => new Failure("hub-busy","Служба не подтвердила одноразовый запрос для этого сеанса. Проверьте связь Agent и Service."),
                    _ when reply.Status == 408 => new Failure("timeout","Время подготовки приложения истекло."),
                    _ => new Failure("hub-preparation","Служба не подтвердила подготовку клиента. Проверьте сеанс Windows и версии Agent и Service.")
                };
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested && timeout.IsCancellationRequested)
        {
            throw new Failure("timeout", "Время ожидания службы F5 истекло.");
        }
        catch (Exception e) when (e is IOException or TimeoutException or UnauthorizedAccessException)
        {
            throw new Failure("hub-preparation", "Служба F5 недоступна для проверки прав приложения.");
        }
    }

    /// <summary>Распознаёт главное окно только после проверки клиента и издателя в текущем сеансе.</summary>
    static VendorWindow Find(string key, int session)
    {
        if (key == "ghub") return GHubSettings.LocateWindow(session);
        if (key == "msi") return GuestAppPilot.FindMsi();
        if (key != "nvidia-app") throw new InvalidDataException();
        VendorWindow found=default;
        var clients = Process.GetProcessesByName("NVIDIA App");
        try
        {
            foreach (var process in clients)
            {
                // CEF has several background processes. Only an unambiguous, verified window belongs here.
                if (process.SessionId != session || process.MainWindowHandle == IntPtr.Zero) continue;
                if (found.Ready) return new(0,IntPtr.Zero,true);
                if (!GuestAppPilot.Trusted(process, key, true))
                {
                    Automation.FreeWindowPolicy.Allowed(process,out var elevated);
                    return new VendorWindow(0,IntPtr.Zero,true){Elevated=elevated};
                }
                found = new(process.Id,process.MainWindowHandle);
            }
            return found;
        }
        finally { foreach (var p in clients) p.Dispose(); }
    }

    /// <summary>Для команды открытия использует уже доступное окно либо один штатный запуск. Закрытие не подразумевается.</summary>
    internal static async Task<string> Open(string key, Func<bool> allowed, CancellationToken ct)
    {
        bool Ready() => !ct.IsCancellationRequested && allowed() && Automation.Program.DesktopReady();
        if (!Ready()) return "declined";
        using var self = Process.GetCurrentProcess();
        var window = await VendorWindow.Wait(() => Find(key, self.SessionId), () => LightingSetup.Launch(key, Ready, ct), Ready, ct);
        if (!Ready()) return "declined";
        if (!window.Ready)
        {
            if (key == "nvidia-app" && LightingSetup.InstalledExecutable(key)!=null) return "failed";
            return window.Blocked ? "failed" : "missing";
        }
        using var app = Process.GetProcessById(window.Pid);
        bool Same() => Ready() && !app.HasExited && app.SessionId == self.SessionId && Find(key, self.SessionId) == window;
        if (!(key == "msi" ? GuestAppPilot.TrustedMsiLighting(app) : GuestAppPilot.Trusted(app, key, true)) || !Same())
            return "failed";
        LightingSetup.Reveal(window.Handle, Same);
        if (key == "nvidia-app")
        {
            for (var i=0; i<10 && !LightingSetup.Visible(window.Handle) && Ready(); i++)
                await Task.Delay(100,ct);
            if (!LightingSetup.Visible(window.Handle)) return "failed";
        }
        return Same() ? "opened" : "failed";
    }
}
