using F5.Shared;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace F5.LinuxAgent;

internal sealed record Credentials(string Server, string Id, string Token, string? TlsPin, string Machine) {
    internal Uri Validate() {
        if (BootstrapPairing.Origin(Server) is not {} origin || !BootstrapPairing.StationName(Machine)
            || !Guid.TryParseExact(Id, "N", out _) || !BootstrapPairing.IdValid(Token) || !LocalTls.ValidPin(TlsPin))
            throw new AgentError("Повреждена регистрация F5. Проверьте файл station.json.");
        return origin;
    }
}

// One user owns the station. Refuse shared or redirected state instead of chmod'ing an existing path.
internal sealed partial class StationState : IDisposable {
    const UnixFileMode DirectoryMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
    const UnixFileMode FileModePrivate = UnixFileMode.UserRead | UnixFileMode.UserWrite;
    readonly string root;
    readonly FileStream lease;
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    [StructLayout(LayoutKind.Explicit, Size = 256)]
    struct Statx {
        [FieldOffset(16)] public uint LinkCount;
        [FieldOffset(20)] public uint Uid;
        [FieldOffset(28)] public ushort Mode;
    }
    [DllImport("libc")] static extern uint geteuid();
    [DllImport("libc", SetLastError = true)]
    static extern int statx(int dir, string path, int flags, uint mask, out Statx stat);

    static bool Check(string path, bool folder = false) {
        // Linux statx has the same layout on every supported Ubuntu x64 release.
        if (statx(-100, path, 0x100, 0x7ff, out var s) != 0) { // AT_FDCWD, AT_SYMLINK_NOFOLLOW
            if (Marshal.GetLastPInvokeError() == 2) return false;
            throw new AgentError("Нет доступа к каталогу регистрации F5.");
        }
        if (s.Uid != geteuid() || s.Mode != (folder ? 0x4000 | (int)DirectoryMode : 0x8000 | (int)FileModePrivate)
            || !folder && s.LinkCount != 1)
            throw new AgentError("Проверьте владельца данных F5, отсутствие ссылок и права 700 на каталог и 600 на файлы.");
        return true;
    }

    internal static string DefaultRoot() {
        var state = Environment.GetEnvironmentVariable("XDG_STATE_HOME");
        if (string.IsNullOrWhiteSpace(state) || !Path.IsPathFullyQualified(state)) {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!Path.IsPathFullyQualified(home)) throw new AgentError("Укажите домашний каталог или абсолютный путь XDG_STATE_HOME.");
            state = Path.Combine(home, ".local", "state");
        }
        return Path.Combine(state, "f5-deviceops", "agent");
    }

    internal StationState(string root) {
        this.root = root;
        var parent = Path.GetDirectoryName(root)!;
        Directory.CreateDirectory(parent, DirectoryMode);
        if (!Check(parent, true)) throw new AgentError("Не удалось создать каталог F5.");
        Directory.CreateDirectory(root, DirectoryMode);
        if (!Check(root, true)) throw new AgentError("Не удалось создать каталог агента.");
        var file = Path.Combine(root, "agent.lock");
        var exists = Check(file);
        try {
            lease = new FileStream(file, new FileStreamOptions {
                Mode = exists ? FileMode.Open : FileMode.CreateNew, Share = FileShare.None,
                Access = FileAccess.ReadWrite, UnixCreateMode = exists ? null : FileModePrivate
            });
        } catch (IOException) {
            throw new AgentError("Проверьте, не запущен ли уже агент под этой учётной записью.");
        }
    }

    void Write(string path, byte[] data) {
        var temp = Path.Combine(root, Guid.NewGuid().ToString("N") + ".tmp");
        try {
            using (var stream = new FileStream(temp, new FileStreamOptions {
                Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None, UnixCreateMode = FileModePrivate
            })) {
                stream.Write(data);
                stream.Flush(true);
            }
            File.Move(temp, path, false);
        } finally {
            CryptographicOperations.ZeroMemory(data);
            File.Delete(temp);
        }
    }

    // A lost response can be retried with the same nonce. No ticket, service token or SSH settings are cached.
    internal string Nonce(string ticket, string machine, string user) {
        var path = Path.Combine(root, "pending.key");
        if (!Check(path)) Write(path, RandomNumberGenerator.GetBytes(32));
        if (new FileInfo(path).Length != 32) throw new AgentError("Неверный размер pending.key.");
        var key = File.ReadAllBytes(path);
        try {
            return Convert.ToHexString(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(ticket + "|" + machine + "|" + user)));
        } finally { CryptographicOperations.ZeroMemory(key); }
    }

    internal Credentials? Read() {
        var path = Path.Combine(root, "station.json");
        if (!Check(path)) return null;
        if (new FileInfo(path).Length > 4096) throw new AgentError("Неверный размер station.json.");
        var creds = JsonSerializer.Deserialize<Credentials>(File.ReadAllBytes(path), Json)
            ?? throw new AgentError("Пустая регистрация F5.");
        creds.Validate();
        return creds;
    }

    internal void Save(Credentials creds) {
        creds.Validate();
        Write(Path.Combine(root, "station.json"), JsonSerializer.SerializeToUtf8Bytes(creds, Json));
        File.Delete(Path.Combine(root, "pending.key"));
    }

    public void Dispose() => lease.Dispose();
}
