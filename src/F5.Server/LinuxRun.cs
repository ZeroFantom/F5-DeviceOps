#if F5_LINUX_UNIFIED
using F5.Shared;
using Agent = F5.LinuxAgent;

[assembly: System.Runtime.Versioning.SupportedOSPlatform("linux")]

internal static class LinuxRun {
    internal static async Task Dispatch(string[] args, Func<string[], LinuxHost?, Task> run) {
        var graphical = !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DISPLAY"));
        switch (args) {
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
                    --version                Версия программы
                    Без параметров откроется выбор режима. Без графического сеанса запустится сервер.
                    """);
                return;
            case [] when graphical:
                try { await LinuxDesktop.Launch(run); }
                catch (Exception e) {
                    Console.Error.WriteLine($"Не удалось открыть окно F5 ({e.GetType().Name}). Проверьте X11 или запустите --server, --both либо --agent --headless.");
                    Environment.ExitCode = 1;
                }
                return;
            case [] or ["--server"]:
                await run([], null);
                return;
            case ["--both"] or ["--both", "--headless"]:
                await run([], new LinuxHost(true, CancellationToken.None, null));
                return;
            case ["--agent", ..]:
                if (args.Skip(1).Any(a => a is "--server" or "--agent" or "--both")) break;
                Environment.ExitCode = Agent.Program.Main(args[1..]);
                return;
            case ["--inventory" or "--once" or "--self-test" or "--headless" or "--name" or "--enroll", ..]:
                Environment.ExitCode = Agent.Program.Main(args);
                return;
            default:
                // Preserve offline server maintenance commands and diagnostic subcommands.
                // RunServer rejects any remaining options before starting a live server.
                if (args.Any(a => a is "--server" or "--agent" or "--both")) break;
                await run(args, null);
                return;
        }
        InvalidOptions();
    }

    internal static void InvalidOptions() {
        Console.Error.WriteLine("Выберите один режим F5. Справка по запуску доступна через --help.");
        Environment.ExitCode = 2;
    }
}
#endif
