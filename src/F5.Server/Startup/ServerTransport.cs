using Microsoft.AspNetCore.DataProtection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Net;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Extensions.Hosting;
using F5.Shared;
using F5.SharedStartup;

/// <summary>Создаёт слушатели Kestrel и выбирает сертификат, не подменяя заданный администратором адрес.</summary>
internal static class ServerTransport
{
    /// <summary>Подготавливает HTTPS клуба и loopback для первичной настройки.</summary>
    internal static (AutomaticLocalHttps? Https, InitializationTls? Setup) Configure(
        WebApplicationBuilder builder,
        ManagedServerSettings? hosted,
        bool linuxBundle,
        string dataDir,
        string[] args)
    {
        AutomaticLocalHttps? automaticHttps = null;
        InitializationTls? initializationTls = null;
        if (hosted == null && (OperatingSystem.IsWindows() ||
            linuxBundle) && args.Length == 0 && string.IsNullOrWhiteSpace(builder.Configuration["urls"]) &&
            string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(F5.Shared.DeviceOpsDefaults.Variables.BootstrapOrigin)) && !string.Equals(Environment.GetEnvironmentVariable(F5.Shared.DeviceOpsDefaults.Variables.AutoHttps), "false", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                if (OperatingSystem.IsWindows())
                    automaticHttps = AutomaticLocalHttps.Prepare(dataDir);
                else if (AutomaticLocalHttps.SelectAddress() is { } lan)
                    automaticHttps = LinuxServer.PrepareHttps(dataDir, lan);
                else
                    Console.Error.WriteLine("Для первого запуска и подключения ПК нужен активный частный IPv4 в сети клуба.");
            }
            catch (Exception e)
            {
                StartupDiagnostics.Record("automatic-https", e);
                Console.Error.WriteLine("Автоподготовка LAN HTTPS: " + e.GetType().Name);
            }
        }

        if (hosted is { } settings)
        {
            using var certificates = new X509Store(StoreName.My, StoreLocation.LocalMachine);
            certificates.Open(OpenFlags.ReadOnly);
            var matches = certificates.Certificates.Find(X509FindType.FindByThumbprint, settings.Thumbprint, false);
            if (matches.Count != 1 || !matches[0].HasPrivateKey || matches[0].NotAfter <= DateTime.Now ||
                matches[0].NotBefore > DateTime.Now)
                throw new InvalidOperationException("Сертификат HTTPS отсутствует, недействителен или без закрытого ключа.");
            var cert = matches[0];
            initializationTls = new InitializationTls(IPAddress.Loopback, new Uri(settings.Origin.TrimEnd('/') + "/"), cert,
                false);
            builder.Configuration["AllowedHosts"] = settings.Host + ";localhost;127.0.0.1";
            // The local operator can reach the setup wizard without a DNS or certificate-name exception.
            var loopbackPort = settings.Port == AutomaticLocalHttps.Port ? AutomaticLocalHttps.Port + 1 : AutomaticLocalHttps.Port;
            builder.WebHost.ConfigureKestrel(o =>
            {
                o.ListenAnyIP(settings.Port, listen => listen.UseHttps(cert));
                o.Listen(IPAddress.Loopback, loopbackPort);
            });
        }
        else if (automaticHttps is { } localHttps)
        {
            initializationTls = new InitializationTls(localHttps.Address, new Uri(localHttps.Origin + "/"),
                localHttps.Certificate, true);
            builder.Configuration["AllowedHosts"] = "localhost;127.0.0.1;" + localHttps.Address;
            builder.WebHost.ConfigureKestrel(o =>
            {
                o.Listen(IPAddress.Loopback, AutomaticLocalHttps.Port);
                o.Listen(localHttps.Address, AutomaticLocalHttps.Port, listen => listen.UseHttps(localHttps.Certificate));
            });
            Console.WriteLine("F5 LAN HTTPS: " + localHttps.Origin + " (доверие через комплект Updater)");
        }
        else if (string.IsNullOrWhiteSpace(builder.Configuration["urls"]))
            builder.WebHost.UseUrls($"http://127.0.0.1:{DeviceOpsDefaults.Server.Port}");
        builder.WebHost.ConfigureKestrel(o => o.Limits.MaxRequestBodySize = DeviceOpsDefaults.Server.MaxBodyBytes);
        return (automaticHttps, initializationTls);
    }
}
