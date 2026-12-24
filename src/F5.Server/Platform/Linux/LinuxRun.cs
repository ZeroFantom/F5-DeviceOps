#if F5_LINUX_UNIFIED
using F5.Shared;
using Agent = F5.LinuxAgent;

[assembly: System.Runtime.Versioning.SupportedOSPlatform("linux")]

internal static class LinuxRun {
    internal static async Task Dispatch(string[] args, Func<string[], LinuxHost?, Task> run) {
        var graphical = !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DISPLAY"));
        switch (args) {
            case ["--atspi-worker"]:
                Environment.ExitCode = Agent.LinuxAppPilot.Worker();
                return;
            case ["--version"]:
                Console.WriteLine(ReleaseVersion.Current);
                return;
            case ["--help"] or ["-h"]:
                Console.WriteLine($"""
                    F5 DeviceOps · Linux x64 · {ReleaseVersion.Current}
                    --server                 Сервер и веб-панель в терминале
                    --agent [параметры]      Агент для подключения к серверу
                    --agent --help           Параметры регистрации и запуска агента
                    --both [--headless]      Сервер и местный агент в терминале
                    --desktop [режим]        Окно F5 и системный трей
                    --install-desktop [режим] Установить F5 в меню текущего пользователя
                    --remove-desktop          Удалить ярлык и копию F5, сохранив данные
                    Режимы меню              choose (выбор), server, agent, both
                    --version                Версия программы
                    Без параметров откроется выбор режима. Без графического сеанса запустится сервер.
                    """);
                return;
            case ["--install-desktop"] or ["--install-desktop", "choose" or "server" or "agent" or "both"] or ["--remove-desktop"]:
                try {
                    if (args[0] == "--remove-desktop") {
                        LinuxMenu.Remove();
                        Console.WriteLine("Ярлык и установленная копия F5 удалены. Данные сохранены.");
                    } else {
                        LinuxMenu.Install(args.Length == 1 ? "choose" : args[1]);
                        Console.WriteLine("F5 DeviceOps добавлен в меню приложений.");
                    }
                } catch (Exception e) {
                    Console.Error.WriteLine(MenuFailure(e));
                    Environment.ExitCode = 1;
                }
                return;
            case [] when graphical:
            case ["--desktop"] or ["--desktop", "choose" or "server" or "agent" or "both"]:
                if (!graphical) {
                    Console.Error.WriteLine("Нужен сеанс X11 или XWayland. В терминале используйте --server, --both или --agent --headless.");
                    Environment.ExitCode = 1;
                } else await Launch(args.Length == 2 ? args[1] : "choose");
                return;
            case ["--desktop" or "--install-desktop" or "--remove-desktop", ..]:
                break;
            case [] or ["--server"]:
                await run([], null);
                return;
            case ["--both"] or ["--both", "--headless"]:
                await run([], new LinuxHost(true, CancellationToken.None, null));
                return;
            case ["--agent", ..]:
                if (args.Skip(1).Any(a => a is "--server" or "--agent" or "--both")) break;
                await Station(args[1..]);
                return;
            case ["--inventory" or "--once" or "--self-test" or "--headless" or "--name" or "--enroll", ..]:
                await Station(args);
                return;
            default:
                // Preserve offline server maintenance commands and diagnostic subcommands.
                // RunServer rejects any remaining options before starting a live server.
                if (args.Any(a => a is "--server" or "--agent" or "--both")) break;
                await run(args, null);
                return;
        }
        InvalidOptions();

        async Task Station(string[] options) {
            if (graphical && options is not (["--inventory" or "--self-test" or "--version" or "--help" or "-h"])) {
                try {
                    var startup = Agent.Options.Parse(options);
                    if (!startup.Headless) { await Launch("agent", startup); return; }
                } catch (Agent.AgentError) { /* Main prints the same validation message in either mode. */ }
            }
            Environment.ExitCode = Agent.Program.Main(options);
        }

        async Task Launch(string role, Agent.Options? options = null) {
            try { await LinuxDesktop.Launch(run, role, options); }
            catch (Exception e) {
                Console.Error.WriteLine($"Не удалось открыть окно F5 ({e.GetType().Name}). Проверьте X11 или запустите --server, --both либо --agent --headless.");
                Environment.ExitCode = 1;
            }
        }
    }

    internal static string MenuFailure(Exception e) => e is InvalidOperationException
        ? e.Message : "Не удалось обновить меню приложений. Проверьте права на личные каталоги F5 и свободное место.";

    internal static void InvalidOptions() {
        Console.Error.WriteLine("Выберите один режим F5. Справка по запуску доступна через --help.");
        Environment.ExitCode = 2;
    }
}
#endif
