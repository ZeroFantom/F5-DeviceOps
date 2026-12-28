using F5.Shared;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;

/// <summary>Управляет подписанными клиентами активного пользователя. Службы и дочерние деревья не закрываются.</summary>
internal static partial class ClientProcesses
{
    static readonly SemaphoreSlim Gate = new(1, 1);
    static readonly StringComparer Same = StringComparer.OrdinalIgnoreCase;
    const int TokenSessionId = 12, TokenElevationType = 18, TokenElevation = 20, TokenIsRestricted = 40;
    const string MsiFamily = "9426MICRO-STARINTERNATION.MSICenter_kzh8wxbdkxb8p";
    const string Busy = "Уже идёт подготовка приложения.";
    const string Revoked = "Разрешение на обслуживание отозвано или рабочий стол занят.";
    const string Returned = "Клиент снова запущен или остался в трее. Повторное закрытие не выполнялось.";
    const string Updating = "Обнаружена установка или обновление приложения. Дождитесь окончания и повторите команду.";
    const string Replaced = "Во время проверки изменился процесс или сеанс Windows. Повторите команду.";
    const string Untrusted = "Не удалось подтвердить путь, издателя или владельца процесса. Закрытие запрещено.";

    /// <summary>Проверенные свойства токена одного процесса в активном сеансе Windows.</summary>
    readonly record struct Access(int Session, string Sid, bool Elevated, int Type, bool Admin);
    /// <summary>Снимок процесса для повторной проверки перед закрытием, включая PID и время создания.</summary>
    sealed record Identity(int Pid, long Started, string Image, Access Owner);
    /// <summary>Удерживает открытый дескриптор процесса до окончания операции, исключая подмену PID.</summary>
    sealed record Client(Process Process, Identity Id, bool Main);
    /// <summary>Пользователь физической консоли и его профиль, определённые службой Windows.</summary>
    sealed record ConsoleUser(int Session, string Sid, string Profile);

    [DllImport("kernel32.dll")] static extern uint WTSGetActiveConsoleSessionId();
    [DllImport("wtsapi32.dll", SetLastError=true)]
    static extern bool WTSQueryUserToken(uint session, out SafeAccessTokenHandle token);
    [DllImport("userenv.dll", CharSet=CharSet.Unicode, SetLastError=true)]
    static extern bool GetUserProfileDirectory(SafeAccessTokenHandle token, StringBuilder path, ref int length);
    [DllImport("advapi32.dll", SetLastError=true)]
    static extern bool OpenProcessToken(SafeProcessHandle process, uint access, out SafeAccessTokenHandle token);
    [DllImport("advapi32.dll", SetLastError=true)]
    static extern bool GetTokenInformation(SafeAccessTokenHandle token, int kind, out int data, int length, out int written);
    [DllImport("kernel32.dll", CharSet=CharSet.Unicode, ExactSpelling=true)]
    static extern int GetPackageFamilyName(SafeProcessHandle handle, ref uint length, StringBuilder family);
    [DllImport("kernel32.dll", CharSet=CharSet.Unicode, ExactSpelling=true, SetLastError=true)]
    static extern bool QueryFullProcessImageNameW(SafeProcessHandle process, uint flags, StringBuilder path, ref uint length);

    /// <summary>Извлекает SID пользователя из токена физической консоли, без входа от его имени.</summary>
    static ConsoleUser Current()
    {
        uint session = WTSGetActiveConsoleSessionId();
        if (session is 0 or >int.MaxValue || !WTSQueryUserToken(session, out var token))
            throw new InvalidOperationException("Не удалось определить пользователя активной консоли Windows.");
        using (token)
        using (var user = new WindowsIdentity(token.DangerousGetHandle()))
        {
            int length = 32768;
            var path = new StringBuilder(length);
            if (user.User == null || !GetUserProfileDirectory(token, path, ref length) ||
                !Path.IsPathFullyQualified(path.ToString()) || session != WTSGetActiveConsoleSessionId())
                throw new InvalidOperationException(Replaced);
            return new((int)session, user.User.Value, path.ToString());
        }
    }

    /// <summary>Читает данные через удерживаемый дескриптор Windows, исключая текст заголовка и командную строку.</summary>
    static Identity Read(Process process)
    {
        var handle = process.SafeHandle;
        var path = new StringBuilder(32768);
        uint length = (uint)path.Capacity;
        if (!QueryFullProcessImageNameW(handle, 0, path, ref length) ||
            !OpenProcessToken(handle, 8, out var token)) throw new Win32Exception();
        using (token)
        using (var user = new WindowsIdentity(token.DangerousGetHandle()))
        {
            int Value(int kind) => GetTokenInformation(token, kind, out int data, sizeof(int), out int n) &&
                n == sizeof(int) ? data : throw new Win32Exception();
            // IsInRole duplicates a primary token for impersonation. This handle is query-only.
            // WindowsIdentity.Groups excludes disabled and deny-only SIDs. Reject restricted
            // tokens rather than inferring membership without their restricting SID list.
            if (Value(TokenIsRestricted) != 0 || user.Groups is not {} groups)
                throw new InvalidOperationException(Untrusted);
            var admin = groups.Contains(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null));
            var access = new Access(Value(TokenSessionId), user.User?.Value ?? throw new InvalidOperationException(Untrusted),
                Value(TokenElevation) != 0, Value(TokenElevationType), admin);
            if (access.Session != process.SessionId || process.HasExited) throw new InvalidOperationException(Replaced);
            return new(process.Id, process.StartTime.ToUniversalTime().Ticks, path.ToString(), access);
        }
    }

    /// <summary>Исполнитель UIA требует обычного клиента. Для несоставного токена учитываем права самого Agent.</summary>
    static bool Incompatible(Access target, Access? agent)
    {
        if (!target.Elevated) return false;
        // Worker verifies FreeWindowPolicy, which always requires an ordinary NVIDIA client.
        if (agent == null) return true;
        if (agent.Value.Session != target.Session || agent.Value.Sid != target.Sid)
            throw new InvalidOperationException(Untrusted);
        // A Windows console with UAC disabled may report both filtered and unfiltered tokens as elevated.
        return target.Type == 2 || !agent.Value.Elevated || target.Admin && !agent.Value.Admin;
    }

    /// <summary>Определяет точный набор пользовательских процессов продукта. Браузеры, службы и Java исключены.</summary>
    static string[] Names(string key) => key switch
    {
        "ghub" => [..ManagedClientIdentity.WindowsFor(key), ..ManagedClientIdentity.TrayFor(key)],
        "msi" => [..ManagedClientIdentity.WindowsFor(key), "LEDKeeper2"],
        "nvidia-app" => ManagedClientIdentity.WindowsFor(key),
        "discord" => ["Discord"],
        "steam" => ["steam", "steamwebhelper"],
        "epic" => ["EpicGamesLauncher", "EpicWebHelper"],
        "riot" => ["RiotClientServices", "RiotClientUx", "RiotClientUxRender"],
        "battlenet" => ["Battle.net", "Battle.net Helper"],
        "ea-app" => ["EADesktop", "EALauncher"],
        "ubisoft" => ["UbisoftConnect", "upc", "UplayWebCore"],
        "gog" => ["GalaxyClient", "GalaxyClient Helper"],
        "tlauncher" => ["TLauncher"],
        _ => throw new InvalidOperationException(Untrusted)
    };

    /// <summary>Разрешает только известное расположение клиента или соседнего помощника из той же установки.</summary>
    static bool Location(string key, string image, string profile, string? launcher)
    {
        var name = Path.GetFileNameWithoutExtension(image);
        if (!Names(key).Contains(name, Same) || !Same.Equals(Path.GetExtension(image), ".exe") ||
            !Path.IsPathFullyQualified(image) || !Same.Equals(Path.GetFullPath(image), image)) return false;
        if (key == "discord")
        {
            string? parent = Path.GetDirectoryName(image);
            string? folder = Path.GetFileName(parent);
            return folder != null && folder.StartsWith("app-", StringComparison.OrdinalIgnoreCase) &&
                Version.TryParse(folder.AsSpan(4), out _) &&
                Same.Equals(Path.GetDirectoryName(parent), Path.Combine(profile, "AppData", "Local", "Discord"));
        }
        if (key == "tlauncher" && Same.Equals(image, Path.Combine(profile, "AppData", "Roaming", ".minecraft", "TLauncher.exe")))
            return true;
        foreach (var root in new[]{Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86})
        {
            var path = ManagedClientIdentity.UtilityPath(key, Environment.GetFolderPath(root));
            if (path == null) continue;
            var directory = Path.GetDirectoryName(path)!;
            if (Same.Equals(image, path) || key == "ghub" && Same.Equals(Path.GetDirectoryName(image), directory)) return true;
            if (key == "msi" && (Same.Equals(Path.GetDirectoryName(image), directory) ||
                Same.Equals(image, Path.Combine(directory, "Mystic Light", "LEDKeeper2.exe")))) return true;
        }
        if (launcher == null || LauncherWorkflow.Find(key) is not {} product ||
            !product.ClientFiles.Contains(Path.GetFileName(launcher), Same)) return false;
        if (Same.Equals(image, launcher)) return true;
        var folderRoot = Path.GetDirectoryName(launcher)!;
        if (key == "steam") return new[]{"cef.win7x64", "cef.win7"}.Any(cef =>
            Same.Equals(image, Path.Combine(folderRoot, "bin", "cef", cef, "steamwebhelper.exe")));
        if (key == "epic" && Same.Equals(name, "EpicWebHelper"))
        {
            var portal = Path.GetDirectoryName(Path.GetDirectoryName(folderRoot));
            return portal != null && Same.Equals(image, Path.Combine(portal, "Extras", "UnrealEngineLauncher", "EpicWebHelper.exe")) ||
                Same.Equals(Path.GetDirectoryName(image), folderRoot);
        }
        return Same.Equals(Path.GetDirectoryName(image), folderRoot);
    }

    /// <summary>Получает подпись пакета MSI Center из системного каталога Appx. Для Store подпись может быть у пакета целиком.</summary>
    static async Task<string?> SignedMsiRoot(CancellationToken ct)
    {
        const string query = "$ErrorActionPreference='Stop'; @(Get-AppxPackage -AllUsers -Name '9426MICRO-STARINTERNATION.MSICenter' | " +
            "Where-Object { $_.PackageFamilyName -eq '9426MICRO-STARINTERNATION.MSICenter_kzh8wxbdkxb8p' -and " +
            "$_.SignatureKind -eq 'Store' -and !$_.IsDevelopmentMode -and $_.Status -eq 'Ok' } | " +
            "Select-Object -ExpandProperty InstallLocation -Unique) | ForEach-Object { $_ }";
        var root = Path.Combine(Environment.SystemDirectory,"WindowsPowerShell","v1.0");
        var info = new ProcessStartInfo(Path.Combine(root,"powershell.exe")){
            UseShellExecute=false, CreateNoWindow=true, RedirectStandardOutput=true, WorkingDirectory=Environment.SystemDirectory
        };
        info.Environment["PSModulePath"] = Path.Combine(root,"Modules");
        foreach (var value in new[]{"-NoProfile", "-NonInteractive", "-Command", query}) info.ArgumentList.Add(value);
        using var child = Process.Start(info) ?? throw new InvalidOperationException(Untrusted);
        try
        {
            var folder = (await child.StandardOutput.ReadToEndAsync(ct)).Trim();
            await child.WaitForExitAsync(ct);
            return child.ExitCode == 0 && !folder.Contains('\n') && Same.Equals(Path.GetDirectoryName(folder),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WindowsApps")) ? folder : null;
        }
        catch (OperationCanceledException)
        {
            if (!child.HasExited) child.Kill(entireProcessTree:false);
            throw;
        }
    }

    /// <summary>Сверяет идентификатор пакета именно у открытого процесса, исключая системный хост окна.</summary>
    static bool StoreClient(Client client, string? folder)
    {
        if (folder == null || !client.Id.Image.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
            !Names("msi").Contains(Path.GetFileNameWithoutExtension(client.Id.Image), Same)) return false;
        uint length = 128;
        var family = new StringBuilder((int)length);
        return GetPackageFamilyName(client.Process.SafeHandle, ref length, family) == 0 && Same.Equals(family.ToString(), MsiFamily);
    }

    /// <summary>Проверяет активные установщики, включая обновления, которые клиент запустил самостоятельно.</summary>
    static bool IsInstaller(string key, string name, int session, int console) =>
        session == console && (name.StartsWith("setup", StringComparison.OrdinalIgnoreCase) ||
            Same.Equals(name, "msiexec") || Same.Equals(name, "Update") ||
            OpenRgbMachine.IsMsiMaintenance(name) && key switch
            {
                "ghub" => name.Contains("lghub", StringComparison.OrdinalIgnoreCase),
                "msi" => name.Contains("msi", StringComparison.OrdinalIgnoreCase) ||
                    name.Contains("mystic", StringComparison.OrdinalIgnoreCase) ||
                    name.Contains("firmware", StringComparison.OrdinalIgnoreCase),
                "nvidia-app" => name.Contains("nvidia", StringComparison.OrdinalIgnoreCase),
                _ => name.Contains(key, StringComparison.OrdinalIgnoreCase)
            });

    /// <summary>Исключает установку Windows и активный установщик в сеансе консоли до первого изменения.</summary>
    static void CheckInstallers(string key, ConsoleUser user)
    {
        using var install = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Installer\InProgress");
        if (install != null) throw new InvalidOperationException(Updating);
        var all = Process.GetProcesses();
        try
        {
            foreach (var process in all)
            {
                try
                {
                    if (IsInstaller(key, process.ProcessName, process.SessionId, user.Session))
                        throw new InvalidOperationException(Updating);
                }
                catch (InvalidOperationException e) when (e.Message != Updating && process.HasExited) { }
            }
        }
        finally { foreach (var process in all) process.Dispose(); }
    }

    /// <summary>Находит только клиентов текущей консоли. Состояние чужих сеансов не влияет на команду.</summary>
    static List<Client> Snapshot(string key, ConsoleUser user, CancellationToken ct)
    {
        var selected = new List<Client>();
        try
        {
            foreach (var name in Names(key))
            {
                ct.ThrowIfCancellationRequested();
                var candidates = Process.GetProcessesByName(name);
                try
                {
                    foreach (var p in candidates)
                    {
                        if (p.SessionId != user.Session || p.HasExited) continue;
                        var id = Read(p);
                        if (id.Owner.Session != user.Session || id.Owner.Sid != user.Sid ||
                            !Same.Equals(Path.GetFileName(id.Image), name + ".exe"))
                            throw new InvalidOperationException(Untrusted);
                        selected.Add(new(p, id, ManagedClientIdentity.WindowsFor(key).Contains(name, Same)));
                        if (selected.Count > 128) throw new InvalidOperationException("Слишком много процессов приложения.");
                    }
                }
                finally
                {
                    foreach (var p in candidates)
                        if (!selected.Any(c => ReferenceEquals(p,c.Process))) p.Dispose();
                }
            }
            return selected;
        }
        catch
        {
            foreach (var process in selected) process.Process.Dispose();
            throw;
        }
    }

    /// <summary>Проверяет все файлы до закрытия первого процесса и удерживает их от замены до конца операции.</summary>
    static async Task Verify(string key, ConsoleUser user, List<Client> selected, List<FileStream> pins, CancellationToken ct)
    {
        string? launcher = null, store = null;
        if (LauncherWorkflow.Find(key) != null)
            LauncherInventory.Collect(resolved:(name,image) => { if (name == key) launcher = image; });
        var checkedImages = new HashSet<string>(Same);
        foreach (var client in selected)
        {
            ct.ThrowIfCancellationRequested();
            string image = client.Id.Image;
            if (OpenRgbMachine.IsMsiMaintenance(image)) throw new InvalidOperationException(Updating);
            LauncherWorkflow.RequireOrdinaryFile(image);
            if (!Location(key, image, user.Profile, launcher))
            {
                if (key != "msi" || !StoreClient(client, store ??= await SignedMsiRoot(ct)))
                    throw new InvalidOperationException(Untrusted);
                pins.Add(File.OpenRead(image));
                continue;
            }
            if (!checkedImages.Add(image)) continue;
            pins.Add(File.OpenRead(image));
            var version = FileVersionInfo.GetVersionInfo(image);
            if (OpenRgbMachine.IsMsiMaintenance(version.OriginalFilename ?? "") ||
                OpenRgbMachine.IsMsiMaintenance(version.FileDescription ?? "")) throw new InvalidOperationException(Updating);
            if (!ManagedClientIdentity.Signed(image, key)) throw new InvalidOperationException(Untrusted);
        }
    }

    /// <summary>Учитывает фоновые процессы G HUB только если основного клиента нет. Рабочее окно сохраняется.</summary>
    static bool RequiresRestart(string key, IEnumerable<Access> windows, IEnumerable<Access> all, Access? agent)
    {
        var relevant = !windows.Any() && ManagedClientIdentity.TrayFor(key).Length > 0 ? all : windows;
        return relevant.Any(o => Incompatible(o, agent));
    }

    /// <summary>Действует однократно по снимку. Повторно появившийся клиент не закрывается автоматически.</summary>
    static async Task<int> Execute(string key, bool explicitClose, Process? agent, Func<bool> allowed, CancellationToken cancel)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        var ct = timeout.Token;
        if (!await Gate.WaitAsync(0, ct)) throw new InvalidOperationException(Busy);
        List<Client> clients = [];
        List<FileStream> pins = [];
        try
        {
            var user = Current();
            void Check()
            {
                ct.ThrowIfCancellationRequested();
                if (!allowed() || WTSGetActiveConsoleSessionId() != user.Session ||
                    File.Exists(Path.Combine(Operations.Root, "migration.json")) ||
                    File.Exists(Path.Combine(Operations.Root, "automation", "studio.claim")))
                    throw new InvalidOperationException(Revoked);
            }
            Check();
            var executor = agent == null ? null : Read(agent);
            if (executor != null && (executor.Owner.Sid != user.Sid || executor.Owner.Session != user.Session))
                throw new InvalidOperationException(Untrusted);
            clients = Snapshot(key, user, ct);
            var windows = clients.Where(c => c.Main).ToArray();
            if (clients.Count == 0 || !explicitClose && !RequiresRestart(key, windows.Select(c => c.Id.Owner),
                clients.Select(c => c.Id.Owner), executor?.Owner)) return 0;
            CheckInstallers(key, user);
            await Verify(key, user, clients, pins, ct);
            CheckInstallers(key, user);
            foreach (var client in clients)
            {
                if (client.Process.HasExited) continue;
                if (Read(client.Process) != client.Id || Current() != user || agent != null && Read(agent) != executor)
                    throw new InvalidOperationException(Replaced);
                Check();
                // Session zero cannot send window messages to the interactive desktop.
                // Keep the handle pinned. Never terminate unrelated descendants, including games.
                if (!client.Process.HasExited) client.Process.Kill(entireProcessTree:false);
            }
            foreach (var client in clients) await client.Process.WaitForExitAsync(ct);
            Check();
            var remaining = Snapshot(key, user, ct);
            try
            {
                if (remaining.Count != 0)
                    throw new InvalidOperationException(Returned);
            }
            finally { foreach (var client in remaining) client.Process.Dispose(); }
            return clients.Count;
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            throw new OperationCanceledException(cancel);
        }
        catch (OperationCanceledException) { throw new TimeoutException("Время подготовки приложения истекло. Проверьте его состояние."); }
        catch (Exception e) when (e is UnauthorizedAccessException or Win32Exception or InvalidDataException or IOException)
        {
            throw new InvalidOperationException(Untrusted, e);
        }
        finally
        {
            foreach (var file in pins) file.Dispose();
            foreach (var client in clients) client.Process.Dispose();
            Gate.Release();
        }
    }

    /// <summary>Обрабатывает явную команду администратора с повторной проверкой происхождения и доступности консоли.</summary>
    internal static async Task<string> Close(Job job, Action<string> progress, CancellationToken ct)
    {
        if (job.State != "delivered" || !ManagedApplications.Allowed(job) || ManagedApplications.Close(job.Kind) is not {} key)
            throw new InvalidOperationException("Закрытие доступно по подтверждённому заданию администратора.");
        var title = key switch
        {
            "ghub" => "Logitech G HUB", "msi" => "MSI Center", "nvidia-app" => "NVIDIA App",
            "discord" => "Discord", _ => LauncherWorkflow.Find(key)!.Name
        };
        progress($"{title} · проверка сеанса, подписей и фоновых процессов.");
        int count = await Execute(key, true, null, () => AppDispatch.CanOpen, ct);
        var note = key == "tlauncher" ? " Процессы Java и игры оставлены без изменений." : "";
        return title + (count == 0 ? " · клиент не запущен." : $" · закрыто процессов · {count}.") + note;
    }

    /// <summary>Подготовка проверенного клиента NVIDIA для Worker с политикой обычного окна перед проверкой драйвера.</summary>
    internal static async Task PrepareNvidia(Job job, Action<string> progress, CancellationToken ct)
    {
        if (job is not { Kind: DeviceOpsDefaults.Commands.UpdateNvidiaDriver, State:"delivered",
            Origin: DeviceOpsDefaults.Server.AdminJobOrigin, ConfirmNvidiaBundle:true, CancelRequested:false })
            throw new InvalidOperationException("Нет подтверждения обслуживания NVIDIA.");
        if (await Execute("nvidia-app", false, null, () => WorkerLaunch.Available, ct) > 0)
            progress("NVIDIA App · закрыт клиент с несовместимыми правами. Ожидаем запуск через Agent.");
    }
}
