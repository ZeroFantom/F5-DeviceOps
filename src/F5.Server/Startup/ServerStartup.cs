using Microsoft.AspNetCore.DataProtection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Net;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Extensions.Hosting;
using F5.Shared;
using F5.SharedStartup;

/// <summary>Владеет блокировкой каталога и ресурсами до завершения работы HTTP-сервера.</summary>
internal static class ServerStartup
{
    /// <summary>Запускает сервер и фиксирует последний достигнутый этап при ошибке.</summary>
#if F5_LINUX_UNIFIED
    internal static async Task RunAsync(string[] args, LinuxHost? localHost)
#else
    internal static async Task RunAsync(string[] args)
#endif
    {
        if (await ServerCommands.TryRunAsync(args))
            return;
        var startupStage = "launch-options";
        try
        {
            if (args.Contains("--managed-service", StringComparer.Ordinal))
                throw new InvalidOperationException("Сервер F5 больше не запускается как служба. Используйте обычный запуск или --configured-https.");
            ServerWindowIcon.Apply();
            startupStage = "https-configuration";
            var serviceMode = args.Contains("--configured-https", StringComparer.Ordinal) ||
                (args.Length == 0 && OperatingSystem.IsWindows() && File.Exists(ManagedServerSettings.SettingsPath));
            ManagedServerSettings? hosted = null;
            if (serviceMode)
            {
                if (!OperatingSystem.IsWindows() || args.Length > 1)
                    throw new InvalidOperationException("Некорректный запуск сервера с настроенным HTTPS.");
                hosted = StartupDiagnostics.ReadHttpsSettings(ManagedServerSettings.SettingsPath);
            }

            startupStage = "host-builder";
            var builder = serviceMode ? WebApplication.CreateBuilder(new WebApplicationOptions { Args = [],
                ContentRootPath = AppContext.BaseDirectory }) : WebApplication.CreateBuilder(new WebApplicationOptions { Args = args, ContentRootPath = Directory.Exists(Path.Combine(AppContext.BaseDirectory, "wwwroot")) ? AppContext.BaseDirectory : null });
            // Keep startup/listening information and operational warnings. Routine HTTP
            // traffic (including OAuth query strings) must not scroll through the console.
            builder.Logging.AddFilter<Microsoft.Extensions.Logging.Console.ConsoleLoggerProvider>("Microsoft.AspNetCore",
                LogLevel.Warning);
            builder.Logging.AddFilter<Microsoft.Extensions.Logging.Console.ConsoleLoggerProvider>("System.Net.Http.HttpClient", LogLevel.Warning);
            if (Environment.GetEnvironmentVariable(F5.Shared.DeviceOpsDefaults.Variables.FaceitClientId) != null)
                builder.Logging.AddFilter("Microsoft.AspNetCore.Hosting.Diagnostics", LogLevel.Warning);
            startupStage = "data-directory";
            var dataDir = ServerDataSafety.DataDirectory();
            if (LinuxServerPackage.Bundled)
            {
                try
                {
                    LinuxServer.EnsurePrivate(dataDir);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    Console.Error.WriteLine("Нужен личный каталог F5_DATA_DIR без ссылок с правами 0700.");
                    Environment.ExitCode = 1;
                    return;
                }
            }

            FileStream dataLock;
            try
            {
                dataLock = ServerDataSafety.Lock(dataDir);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                StartupDiagnostics.Record(startupStage, e);
                Console.Error.WriteLine("Не удалось открыть каталог данных F5 Server. Закройте другие экземпляры сервера или резервное копирование и проверьте доступ к каталогу.");
                Environment.ExitCode = 1;
                return;
            }

            using var ownedDataLock = dataLock;
            startupStage = "linux-station-payload";
            using var linuxPackage = LinuxServerPackage.Load();
            startupStage = "admin-key";
            string key;
            try
            {
                var supplied = Environment.GetEnvironmentVariable(F5.Shared.DeviceOpsDefaults.Variables.AdminKey);
                key = string.IsNullOrWhiteSpace(supplied) ? ServerAdminKey.LoadOrCreate(dataDir) : supplied;
                if (key.Length < DeviceOpsDefaults.Server.MinimumAdminKeyLength)
                    throw new InvalidDataException($"Некорректный ключ администратора (минимум {DeviceOpsDefaults.Server.MinimumAdminKeyLength} символа).");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                StartupDiagnostics.Record(startupStage, e);
                Console.Error.WriteLine("Не удалось прочитать или создать admin.key. Закройте программу, удерживающую файл, и повторите запуск. Проверьте права доступа и целостность ключа. Не удаляйте существующий ключ.");
                Environment.ExitCode = 1;
                return;
            }

            startupStage = "https-certificates";
            var(automaticHttps, initializationTls) = ServerTransport.Configure(builder, hosted, linuxPackage != null,
                dataDir, args);
            var advertisedOrigin = hosted?.Origin ?? automaticHttps?.Origin ?? Environment.GetEnvironmentVariable(F5.Shared.DeviceOpsDefaults.Variables.BootstrapOrigin);
            startupStage = "database-and-services";
            builder.Services.AddDeviceOps(dataDir, key, advertisedOrigin, automaticHttps, linuxPackage != null);
            startupStage = "host-build";
            var app = builder.Build();
            startupStage = "endpoint-registration";
#if F5_LINUX_UNIFIED
            var desktop = localHost?.Desktop == true;
#else
            const bool desktop = false;
#endif
            var initializationEndpoints = await app.MapDeviceOpsAsync(
                dataDir, advertisedOrigin, automaticHttps, initializationTls, desktop);
            startupStage = "listen-or-run";
#if F5_LINUX_UNIFIED
            if (localHost != null)
            {
                await localHost.Serve(
                    app,
                    app.Services.GetRequiredService<Store>(),
                    automaticHttps,
                    app.Services.GetRequiredService<InitializationGate>(),
                    initializationEndpoints);
                return;
            }

#endif
            app.Run();
        }
        catch (Exception e)
        {
            StartupDiagnostics.Record(startupStage, e);
            Environment.ExitCode = 1;
        }
#if F5_LINUX_UNIFIED
        finally
        {
            // Also cover early returns when the working directory is busy or inaccessible.
            if (Environment.ExitCode != 0)
                localHost?.Fail(startupStage);
        }
#endif
    }
}
