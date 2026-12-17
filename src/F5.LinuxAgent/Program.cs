using Avalonia;
using F5.Shared;
using System.Net;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.Json;

[assembly: SupportedOSPlatform("linux")]
namespace F5.LinuxAgent;

internal sealed record Options(string? Bundle = null, string? Name = null, bool Once = false, bool Headless = false) {
    // Set only by the local server after its own setup has completed. Never a CLI argument.
    internal Func<StationState, Credentials?, Credentials>? Local { get; init; }
    internal static Options Parse(string[] args) {
        var settings = new Options();
        for (int i = 0; i < args.Length; i++) {
            settings = args[i] switch {
                "--once" => settings with { Once = true, Headless = true },
                "--headless" => settings with { Headless = true },
                "--enroll" when i + 1 < args.Length && settings.Bundle == null => settings with { Bundle = args[++i] },
                "--name" when i + 1 < args.Length && settings.Name == null && BootstrapPairing.StationName(args[i + 1]) =>
                    settings with { Name = args[++i] },
                _ => throw new AgentError("Проверьте параметры запуска с помощью --help.")
            };
        }
        return settings;
    }
}

internal static class Program {
    internal static string Explain(Exception error) => error switch {
        AgentError e => e.Message,
        JsonException or InvalidDataException => "Не удалось прочитать данные F5. Проверьте ZIP, JSON и версию сервера.",
        HttpRequestException { StatusCode: HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden } =>
            "Сервер отклонил регистрацию. Проверьте станцию в веб-панели.",
        HttpRequestException { StatusCode: {} code } => $"Сервер ответил HTTP {(int)code}.",
        HttpRequestException => "Сервер недоступен. Проверьте локальную сеть, сертификат и время.",
        TaskCanceledException or TimeoutException => "Истекло время ожидания сервера.",
        UnauthorizedAccessException or IOException => "Проверьте путь к комплекту и права на данные агента.",
        _ => "Не удалось запустить агент Linux. Для работы в терминале используйте --headless."
    };

    internal static async Task Connect(Options options, Events events, CancellationToken ct) {
        using var state = new StationState(StationState.DefaultRoot());
        var creds = state.Read();
        if (options.Local != null) {
            creds = options.Local(state, creds);
        } else if (creds == null) {
            if (options.Bundle == null) throw new MissingInvitationError();
            events.Status("Регистрация на сервере", false);
            creds = await Enrollment.Register(state, options.Bundle, options.Name ?? BootstrapPairing.LocalStationName, ct);
        } else if (options.Bundle != null || options.Name != null && options.Name != creds.Machine) {
            throw new AgentError("Станция уже зарегистрирована. Запустите агент без --enroll и --name.");
        }
        events.Status("Подключение к серверу", false);
        using var client = Enrollment.Client(creds.Validate(), creds.TlsPin);
        await new StationSession(client, creds, events).Run(options.Once, ct);
    }

    [STAThread]
    public static int Main(string[] args) {
        try {
            if (!OperatingSystem.IsLinux()) throw new AgentError("Требуется Linux x64.");
            if (args is ["--atspi-worker"]) return LinuxAppPilot.Worker();
            if (args is ["--version"]) { Console.WriteLine(ReleaseVersion.Current); return 0; }
            if (args is ["--help"] or ["-h"]) {
                Console.WriteLine($"""
                    F5 Agent · Linux x64 · {ReleaseVersion.Current}
                    --enroll <ZIP или JSON>   Первое подключение к серверу
                    --name PC01              Имя станции при регистрации, до 15 символов
                    --headless               Фоновый режим в терминале без окна
                    --once                   Один обмен с сервером и выход
                    --inventory              Локальная инвентаризация без отправки
                    --version                Версия агента
                    --self-test              Локальные тесты без регистрации
                    Без параметров агент использует сохранённую регистрацию.
                    """);
                return 0;
            }
            if (args is ["--self-test"]) { Tests.Run().GetAwaiter().GetResult(); return 0; }
            if (args is ["--inventory"]) {
                Console.WriteLine(JsonSerializer.Serialize(Inventory.Capture(BootstrapPairing.LocalStationName), StationState.Json));
                return 0;
            }
            var options = Options.Parse(args);
            if (!options.Headless && !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DISPLAY"))) {
                Desktop.Startup = options;
                return AppBuilder.Configure<Desktop>().UseX11().UseSkia()
                    .StartWithClassicDesktopLifetime([], Avalonia.Controls.ShutdownMode.OnMainWindowClose);
            }
            using var stop = new CancellationTokenSource();
            using var term = PosixSignalRegistration.Create(PosixSignal.SIGTERM, ctx => { ctx.Cancel = true; stop.Cancel(); });
            using var interrupt = PosixSignalRegistration.Create(PosixSignal.SIGINT, ctx => { ctx.Cancel = true; stop.Cancel(); });
            string? last = null;
            var events = new Events((text, _) => {
                if (text == last) return;
                last = text;
                Console.WriteLine($"F5 Agent · {text}");
            }, s => Console.WriteLine($"{s.Machine} · {s.Os} · устройств {s.Devices.Length}"));
            try { Connect(options, events, stop.Token).GetAwaiter().GetResult(); }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            return 0;
        } catch (Exception e) {
            Console.Error.WriteLine(args is ["--self-test"] ? e : Explain(e));
            return 1;
        }
    }
}
