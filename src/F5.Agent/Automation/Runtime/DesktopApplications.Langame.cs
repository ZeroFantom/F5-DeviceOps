using System.Diagnostics;
using F5.Shared;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.UIA3;

namespace F5.AgentInternal.Automation;

internal static partial class Program
{
    /// <summary>Работает только с активным окном оболочки и её WebView2 в текущем сеансе. Входом управляет LGSPlay.</summary>
    static async Task<string> LaunchLangame(Func<bool> guard, CancellationToken stop)
    {
        const string uncertain = "langame-unconfirmed";
        var fallback = "langame-shell";
        var clock = Stopwatch.StartNew();
        try
        {
            var window = GetForegroundWindow();
            if (window == IntPtr.Zero || GetWindowThreadProcessId(window, out var owner) == 0) return fallback;
            using var shell = Process.GetProcessById(checked((int)owner));
            if (!FreeWindowPolicy.Allowed(shell) || !InstalledLangame(shell)) return fallback;
            var session = shell.SessionId;
            var started = shell.StartTime.ToUniversalTime();
            bool Current() => clock.Elapsed < TimeSpan.FromSeconds(25) && !stop.IsCancellationRequested && guard() &&
                !shell.HasExited && shell.StartTime.ToUniversalTime() == started && GetForegroundWindow() == window &&
                GetWindowThreadProcessId(window, out var current) != 0 && current == owner;
            if (!Current()) return fallback;
            if (SessionProcess("cs2", session)) return "langame-busy";

            using var automation = new UIA3Automation { TransactionTimeout = TimeSpan.FromSeconds(3) };
            var catalog = new LangameCatalog(automation, window, shell, Current);
            fallback = "langame-search";
            var search = catalog.Search();
            if (search == null)
            {
                var menu = catalog.Action("Выбрать игру");
                if (menu == null || !menu.Equals(catalog.Action("Выбрать игру")) || !Current()) return fallback;
                menu.Patterns.Invoke.Pattern.Invoke();
                for (int i = 0; i < 12 && search == null; i++)
                {
                    await Task.Delay(250, stop);
                    search = catalog.Search();
                }
            }
            if (search == null || !catalog.Matches(search, string.Empty) || !Current()) return fallback;
            search.Patterns.Value.Pattern.SetValue(LangameLaunch.Title);
            fallback = "langame-selection";
            AutomationElement? result = null;
            // Only reads may be repeated. Match the exact same row twice after filtering.
            for (int i = 0; i < 14; i++)
            {
                await Task.Delay(300, stop);
                if (!catalog.Matches(search, LangameLaunch.Title)) return fallback;
                var row = catalog.Action(LangameLaunch.Title);
                if (row != null && row.Equals(result))
                {
                    if (SessionProcess("cs2", session)) return "langame-busy";
                    if (!catalog.Matches(search, LangameLaunch.Title) || !row.Equals(catalog.Action(LangameLaunch.Title))
                        || !Current()) return fallback;
                    // Invoke can fail after acceptance. Never repeat or fall back to Steam.
                    fallback = uncertain;
                    var invoked = DateTime.UtcNow;
                    row.Patterns.Invoke.Pattern.Invoke();
                    return await ObserveLangame(session, invoked, guard, stop);
                }
                result = row;
            }
            if (catalog.Matches(search, LangameLaunch.Title) && Current())
                search.Patterns.Value.Pattern.SetValue(string.Empty);
            return fallback;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Provider exceptions can contain private display text. Return closed diagnostic codes only.
            return fallback;
        }
    }

    static bool InstalledLangame(Process shell)
    {
        if (shell.MainModule?.FileName is not { } path) return false;
        LauncherWorkflow.RequireOrdinaryFile(path);
        var roots = new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 };
        if (!roots.Select(Environment.GetFolderPath).Any(root => root.Length > 0 &&
            path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))) return false;
        var info = FileVersionInfo.GetVersionInfo(path);
        return new[] { info.ProductName, info.FileDescription, shell.ProcessName }
            .Any(name => name?.StartsWith("LANGAME", StringComparison.OrdinalIgnoreCase) == true);
    }

    /// <summary>Ищет только известные элементы LANGAME в текущем окне. Не читает содержимое произвольных полей.</summary>
    sealed class LangameCatalog(UIA3Automation automation, IntPtr window, Process shell, Func<bool> current)
    {
        AutomationElement Root()
        {
            if (!current()) throw new InvalidOperationException();
            var root = automation.FromHandle(window);
            if (root.IsOffscreen || !root.IsEnabled || !FreeWindowPolicy.SafeRoot(root, shell.Id))
                throw new InvalidOperationException();
            return root;
        }

        bool Available(AutomationElement item)
        {
            if (item.IsOffscreen || !item.IsEnabled || item.BoundingRectangle.IsEmpty || item.Properties.IsPassword.Value)
                return false;
            var pid = item.Properties.ProcessId.Value;
            if (pid == shell.Id) return true;
            using var host = Process.GetProcessById(pid);
            if (!host.ProcessName.Equals("msedgewebview2", StringComparison.OrdinalIgnoreCase)) return false;
            var tree = new Dictionary<int, DateTime> { [shell.Id] = shell.StartTime.ToUniversalTime() };
            return ProcessTree.UpdateBounded(tree, 64).Contains(pid);
        }

        internal AutomationElement? Action(string caption) =>
            Root().FindAllDescendants(cf => cf.ByName(caption))
                .Where(e => e.ControlType is ControlType.Button or ControlType.Hyperlink or ControlType.ListItem
                    or ControlType.DataItem or ControlType.Text or ControlType.Custom)
                .Where(e => e.Name == caption && e.Patterns.Invoke.IsSupported && Available(e)).SingleOrDefault();

        internal AutomationElement? Search() =>
            Root().FindAllDescendants(cf => cf.ByControlType(ControlType.Edit))
                .Where(e => Available(e) && e.Patterns.Value.IsSupported && !e.Patterns.Value.Pattern.IsReadOnly.Value)
                .Where(e => e.Name.Trim().TrimEnd('.', '…') is "Поиск" or "Найти игру" or "Выбрать игру"
                    or "Поиск игры" or "Поиск игр" or "Поиск по играм" or "Поиск по названию")
                .SingleOrDefault();

        internal bool Matches(AutomationElement input, string expected) =>
            Search() is { } field && input.Equals(field) && field.Patterns.Value.Pattern.Value.Value == expected;
    }

    static bool SessionProcess(string name, int session)
    {
        var running = Process.GetProcessesByName(name);
        try { return running.Any(p => !p.HasExited && p.SessionId == session); }
        finally { foreach (var p in running) p.Dispose(); }
    }

    /// <summary>Пассивно ждёт новое активное окно CS2 в том же сеансе. Никаких действий в Steam или окнах входа.</summary>
    static async Task<string> ObserveLangame(int session, DateTime invoked, Func<bool> guard, CancellationToken stop)
    {
        var clock = Stopwatch.StartNew();
        var broker = false;
        while (clock.Elapsed < TimeSpan.FromSeconds(60) && guard())
        {
            await Task.Delay(500, stop);
            broker |= SessionProcess("LGSPlay", session);
            if (!broker || !SessionProcess("steam", session)) continue;
            var game = GetForegroundWindow();
            if (game == IntPtr.Zero || GetWindowThreadProcessId(game, out var pid) == 0) continue;
            using var process = Process.GetProcessById(checked((int)pid));
            if (process.SessionId == session && process.ProcessName.Equals("cs2", StringComparison.OrdinalIgnoreCase) &&
                process.StartTime.ToUniversalTime() >= invoked && process.MainWindowHandle == game && !process.HasExited &&
                guard() && game == GetForegroundWindow()) return LangameLaunch.Window;
        }
        return "langame-unconfirmed";
    }
}
