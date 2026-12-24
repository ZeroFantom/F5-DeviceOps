#if F5_LINUX_UNIFIED
using Avalonia.Threading;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

// A menu launch while the GUI is in the tray only raises its window. Never relay
// paths, invitations, arguments or commands. No file to clean up after a crash.
internal static class LinuxActivation {
    [DllImport("libc")] static extern uint geteuid();
    [DllImport("libc")] static extern int getsockopt(SafeSocketHandle socket, int level, int name, out Peer peer, ref uint length);
    [StructLayout(LayoutKind.Sequential)] struct Peer { internal int Pid; internal uint Uid, Gid; }
    static bool SameUser(Socket socket) {
        uint length = 12;
        return getsockopt(socket.SafeHandle, 1, 17, out var peer, ref length) == 0 && length == 12 && peer.Uid == geteuid();
    }

    internal static Socket? ListenOrRaise() {
        var scope = string.Join('\n', Environment.GetEnvironmentVariable("DISPLAY"),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify),
            Environment.GetEnvironmentVariable(F5.Shared.DeviceOpsDefaults.Variables.DataDir));
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(scope)));
        var address = new UnixDomainSocketEndPoint($"\0f5-ui-{geteuid()}-{hash}");
        var server = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try {
            server.Bind(address);
            server.Listen(8);
            return server;
        } catch (SocketException e) when (e.SocketErrorCode == SocketError.AddressAlreadyInUse) {
            server.Dispose();
            using var signal = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            signal.ConnectAsync(address, timeout.Token).AsTask().GetAwaiter().GetResult();
            if (!SameUser(signal)) throw new UnauthorizedAccessException();
            return null;
        } catch { server.Dispose(); throw; }
    }

    internal static async Task Accept(Socket server, Action raise, CancellationToken stop) {
        try {
            while (!stop.IsCancellationRequested) {
                using var signal = await server.AcceptAsync(stop).ConfigureAwait(false);
                if (SameUser(signal)) Dispatcher.UIThread.Post(raise);
            }
        } catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
    }
}
#endif
