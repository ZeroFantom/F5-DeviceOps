using F5.Shared;
using System.Net;
using System.Net.Sockets;

namespace F5.LinuxAgent;

// The station decides which local controller may receive the color. The job
// supplies neither the endpoint, the controller index nor an SDK command.
internal static partial class Lighting {
    internal static Task<JobResult> Apply(string kind, string? color, CancellationToken ct) =>
        Apply(kind, color, 6742, TimeSpan.FromSeconds(4), ct);

    sealed class Unsupported(string message) : Exception(message);

    static async Task<JobResult> Apply(string kind, string? color, int port, TimeSpan limit, CancellationToken ct) {
        if (kind is not ("rgb-pc" or "rgb-mouse") || !OpenRgbCommand.ValidColor(color))
            return new("declined", "Подсветка Linux принимает цвет в формате #RRGGBB для платы или мыши.");
        var label = kind == "rgb-pc" ? "плата MSI" : "мышь Logitech";
        var hex = color!.ToUpperInvariant();
        var rgb = Convert.FromHexString(hex.AsSpan(1));
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(limit);
        var token = deadline.Token;
        bool connected = false;
        ct.ThrowIfCancellationRequested();
        try {
            using var client = new TcpClient(AddressFamily.InterNetwork) { NoDelay = true };
            await client.ConnectAsync(IPAddress.Loopback, port, token);
            connected = true;
            var sdk = new Sdk(client.GetStream(), token);
            var target = await sdk.Select(kind, label);

            // Protocol 4 uses positional indexes. Re-read the identity immediately
            // before acting and stop on unsolicited device-list changes.
            async Task<Controller> Current() {
                var current = await sdk.Describe(target.Index);
                if (current.Id != target.Id || current.Colors.Length != target.Id.Leds || client.Available != 0)
                    throw new InvalidDataException();
                return current;
            }

            var ready = await Current();
            if (!ready.Writable) {
                if (!ready.CanSelectDirect)
                    throw new Unsupported($"OpenRGB · {label}. Нужен режим Direct или Static с управлением отдельными светодиодами.");
                await sdk.SelectDirect(target.Index);
                ready = await Current();
                if (!ready.Direct)
                    return new("failed", $"OpenRGB · {label}. SDK не подтвердил режим Direct. Выберите его в OpenRGB.");
            }

            await sdk.SetColor(target.Index, ready.Id.Leds, rgb);
            // UPDATELEDS has no acknowledgment. Some SDK caches lag behind the
            // write. Repeat only the read and never report a physical measurement.
            for (int attempt = 0; attempt < 3; attempt++) {
                if (attempt != 0) await Task.Delay(100, token);
                var after = await Current();
                if (!after.Writable || after.ActiveMode != ready.ActiveMode) break;
                if (after.Matches(rgb))
                    return new("completed", $"OpenRGB · {label}. SDK подтвердил {hex} для всех светодиодов. Проверьте подсветку визуально.");
            }
            return new("failed", $"OpenRGB · {label}. SDK не подтвердил {hex} на всех светодиодах. Проверьте режим и другие программы подсветки.");
        } catch (Unsupported e) {
            return new("declined", e.Message);
        } catch (OperationCanceledException) when (!ct.IsCancellationRequested) {
            return new("failed", $"OpenRGB · {label}. Истекло время ожидания SDK, цвет не подтверждён.");
        } catch (SocketException) when (!connected) {
            return new("failed", "Не удалось подключиться к OpenRGB. Запустите локальный SDK-сервер на 127.0.0.1:6742.");
        } catch (Exception e) when (e is IOException or SocketException or InvalidDataException) {
            return new("failed", $"OpenRGB · {label}. Связь прервана, список устройств изменился или SDK прислал неверные данные. Цвет не подтверждён.");
        }
    }
}
