using F5.Shared;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;

namespace F5.LinuxAgent;

internal class AgentError(string message) : Exception(message);
internal sealed class MissingInvitationError() : AgentError("Укажите комплект станции через --enroll F5-Club-Updater.zip.");

internal static class Enrollment {
    internal static BootstrapBundle Read(string file) {
        const int maxJson = 8192;
        using var stream = File.OpenRead(file);
        if (file.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) {
            if (stream.Length > 1024L * 1024 * 1024) throw new AgentError("Слишком большой архив F5.");
            // Never extract or execute Windows programs in a station bundle.
            using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
            var configs = archive.Entries.Where(e => e.FullName == "updater/F5-enrollment.json").Take(2).ToArray();
            if (configs.Length != 1 || configs[0].Length > maxJson)
                throw new AgentError("Ожидается ZIP с единственным файлом updater/F5-enrollment.json.");
            using var config = configs[0].Open();
            return ReadBounded(config);
        }
        return ReadBounded(stream);

        static BootstrapBundle ReadBounded(Stream stream) {
            Span<byte> data = stackalloc byte[maxJson + 1];
            var n = stream.ReadAtLeast(data, data.Length, false);
            if (n > maxJson) throw new AgentError("Слишком большой файл приглашения.");
            return JsonSerializer.Deserialize<BootstrapBundle>(data[..n], StationState.Json)
                ?? throw new AgentError("Пустое приглашение F5.");
        }
    }

    internal static Uri Validate(BootstrapBundle ticket) {
        if (BootstrapPairing.Origin(ticket.Server) is not {} origin
            || !BootstrapPairing.IdValid(ticket.Ticket) || !LocalTls.ValidPin(ticket.TlsPin)
            || ticket.Version != ReleaseVersion.Current || ticket.ExpiresAt <= DateTimeOffset.UtcNow)
            throw new AgentError("Проверьте время на ПК и скачайте новый комплект с сервера версии " + ReleaseVersion.Current + ".");
        return origin;
    }

    // Resolve only when connecting, and connect to exactly the address that passed the local-network check.
    internal static HttpClient Client(Uri origin, string? tlsPin) {
        var handler = new SocketsHttpHandler {
            AllowAutoRedirect = false, UseCookies = false, UseProxy = false,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            ConnectCallback = async (context, token) => {
                var addresses = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, AddressFamily.InterNetwork, token);
                var ip = addresses.FirstOrDefault(BootstrapPairing.ServerAddress)
                    ?? throw new HttpRequestException("F5 LAN address unavailable");
                var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                try {
                    if (BootstrapPairing.OwnLanAddress(ip)) socket.Bind(new IPEndPoint(ip, 0));
                    await socket.ConnectAsync(ip, context.DnsEndPoint.Port, token);
                    return new NetworkStream(socket, true);
                } catch { socket.Dispose(); throw; }
            }
        };
        if (tlsPin != null)
            handler.SslOptions.RemoteCertificateValidationCallback = (_, cert, _, errors) =>
                cert is X509Certificate2 certificate && LocalTls.VerifyForOrigin(certificate, errors, tlsPin, origin);
        return new HttpClient(handler) {
            BaseAddress = origin, Timeout = TimeSpan.FromSeconds(15), MaxResponseContentBufferSize = 1024 * 1024
        };
    }

    /// <summary>Registers the local Linux agent with the issuing LAN server and saves only its agent credentials.</summary>
    /// <param name="state">Private, locked per-user state providing the retry identity.</param>
    /// <param name="bundlePath">Path to the complete station ZIP or its enrollment JSON.</param>
    /// <param name="machine">Validated station name, stable across retries.</param>
    /// <param name="ct">Cancels the HTTPS request.</param>
    internal static async Task<Credentials> Register(StationState state, string bundlePath, string machine, CancellationToken ct) {
        var ticket = Read(bundlePath);
        var origin = Validate(ticket);
        if (!BootstrapPairing.StationName(machine))
            throw new AgentError("Укажите --name PC01. Сервер принимает от 1 до 15 букв, цифр, дефис или подчёркивание.");
        var user = Environment.UserName;
        if (!ManagedInstallChannel.LocalAccountName(user))
            throw new AgentError("Используйте обычную локальную учётную запись с именем до 20 символов.");
        var request = new BootstrapAutoRequest(ticket.Ticket, state.Nonce(ticket.Ticket, machine, user), machine, ReleaseVersion.Current, user);
        using var client = Client(origin, ticket.TlsPin);
        var grant = await RequestGrant(client, request, Task.Delay, ct);
        if (grant == null || grant.Machine != machine || grant.AgentUser != user ||
            BootstrapPairing.Origin(grant.Server) != origin || grant.AgentToken == grant.ServiceToken)
            throw new AgentError("Приглашение не соответствует станции.");
        var credentials = new Credentials(origin.AbsoluteUri, grant.Id, grant.AgentToken, ticket.TlsPin, machine);
        state.Save(credentials);
        return credentials;
    }

    internal static async Task<BootstrapAutoGrant?> RequestGrant(HttpClient client, BootstrapAutoRequest request,
        Func<TimeSpan, CancellationToken, Task> delay, CancellationToken ct) {
        // A lost response must replay exactly the same server-bound request and nonce.
        // Never retry an explicit admission denial or switch to an unpinned endpoint.
        var retry = new ConnectionRetry();
        for (int attempt = 1; ; attempt++) {
            ct.ThrowIfCancellationRequested();
            try {
                using var response = await client.PostAsJsonAsync("/api/bootstrap/auto", request, ct);
                if (response.StatusCode == HttpStatusCode.OK)
                    return await response.Content.ReadFromJsonAsync<BootstrapAutoGrant>(cancellationToken: ct);
                if (attempt >= 3 || response.StatusCode is not (HttpStatusCode.RequestTimeout or HttpStatusCode.BadGateway
                    or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout))
                    throw Denied(response);
            } catch (Exception e) when (attempt < 3 && !ct.IsCancellationRequested &&
                e is TaskCanceledException or HttpRequestException { StatusCode: null,
                    HttpRequestError: HttpRequestError.ConnectionError or HttpRequestError.NameResolutionError or HttpRequestError.ResponseEnded }) {
                // Retry a transient transport failure, including a truncated response.
            }
            retry.Failed(Environment.TickCount64, Random.Shared.Next(1001));
            await delay(retry.Remaining(Environment.TickCount64), ct);
        }
    }

    static AgentError Denied(HttpResponseMessage response) {
        var reason = response.Headers.TryGetValues("X-F5-Bootstrap-Reason", out var reasons) ? reasons.FirstOrDefault() : null;
        return new AgentError($"Регистрация F5, HTTP {(int)response.StatusCode}. " + (response.StatusCode switch {
            HttpStatusCode.Forbidden when reason == "host-name" => "Для локального сервера оставьте имя ПК по умолчанию.",
            HttpStatusCode.Forbidden when reason == "network" => "Проверьте подключение к локальной сети сервера.",
            HttpStatusCode.Forbidden when reason == "invitation" => "Сервер отклонил приглашение. Скачайте новый архив в панели клуба.",
            HttpStatusCode.Forbidden when reason == "address-changed" => "С момента регистрации изменился IP станции. Восстановите прежний адрес и повторите попытку.",
            HttpStatusCode.Forbidden => "Проверьте приглашение и локальную сеть, загрузите свежий ZIP.",
            HttpStatusCode.Conflict => "Проверьте, не заняты ли имя или адрес ПК и готов ли сервер к установке.",
            HttpStatusCode.ServiceUnavailable => "Сервер готовит комплект станции. Повторите попытку позже.",
            HttpStatusCode.TooManyRequests => "Достигнут лимит приглашений. Получите новый комплект в панели.",
            _ => "Проверьте версию сервера и комплект станции."
        }));
    }
}
