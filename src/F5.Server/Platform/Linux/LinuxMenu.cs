#if F5_LINUX_UNIFIED
using F5.Shared;
using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

internal static class LinuxMenu {
    const UnixFileMode Private = UnixFileMode.UserRead | UnixFileMode.UserWrite;
    const UnixFileMode Executable = Private | UnixFileMode.UserExecute;
    const string Owner = "F5.DeviceOps.LinuxMenu/1";

    internal static byte[] IconBytes {
        get {
            using var stream = typeof(LinuxMenu).Assembly.GetManifestResourceStream("F5.Linux.Icon")
                ?? throw new InvalidDataException("Значок F5 не найден.");
            using var icon = new MemoryStream();
            stream.CopyTo(icon);
            return icon.ToArray();
        }
    }

    // statx with AT_SYMLINK_NOFOLLOW also catches broken links, FIFOs and hard
    // links. Use the same Linux ABI as the private station credentials store.
    [StructLayout(LayoutKind.Explicit, Size = 256)]
    struct Stat {
        [FieldOffset(16)] internal uint Links;
        [FieldOffset(20)] internal uint Uid;
        [FieldOffset(28)] internal ushort Mode;
        [FieldOffset(32)] internal ulong Inode;
        [FieldOffset(40)] internal ulong Size;
        [FieldOffset(112)] internal long Modified;
        [FieldOffset(120)] internal uint Nanos;
        [FieldOffset(136)] internal ulong Device;
        internal readonly string Stamp => $"{Device:x}-{Inode:x}-{Size:x}-{Modified:x}-{Nanos:x}";
    }
    [DllImport("libc")] static extern uint geteuid();
    [DllImport("libc", SetLastError = true)]
    static extern int statx(int dir, string path, int flags, uint mask, out Stat stat);
    [DllImport("libc")] static extern SafeFileHandle open(string path, int flags);
    [DllImport("libc")] static extern int flock(SafeFileHandle fd, int operation);

    static IOException Conflict() => new("Проверьте владельца и права файлов меню F5. Ссылки и посторонние файлы не заменяются.");
    static Stat? Inspect(string path, bool running = false) {
        if (statx(-100, path, running ? 0 : 0x100, 0x7ff, out var s) == 0) return s;
        if (!running && Marshal.GetLastPInvokeError() == 2) return null;
        throw Conflict();
    }

    static bool Folder(string path, bool create, bool privateFolder = false) {
        var current = "/";
        foreach (var part in path.Split('/', StringSplitOptions.RemoveEmptyEntries)) {
            current = Path.Combine(current, part);
            if (Inspect(current) is not {} s) {
                if (!create) return false;
                Directory.CreateDirectory(current, Executable);
                s = Inspect(current) ?? throw Conflict();
            }
            bool mine = s.Uid == geteuid();
            // Root-owned sticky ancestors (/tmp) cannot be used to replace a
            // child owned by the caller. Never chmod a shared XDG directory.
            bool stickyRoot = s.Uid == 0 && (s.Mode & (int)UnixFileMode.StickyBit) != 0;
            if ((s.Mode & 0xf000) != 0x4000 || (!mine && (s.Uid != 0 || current == path)) ||
                (!stickyRoot && (s.Mode & (int)(UnixFileMode.GroupWrite | UnixFileMode.OtherWrite)) != 0) ||
                (privateFolder && current == path && (s.Mode & 0xfff) != (int)Executable))
                throw Conflict();
        }
        return true;
    }

    static string? CheckFile(string path, bool binary = false) {
        if (Inspect(path) is not {} s) return null;
        if (s.Links != 1 || s.Uid != geteuid() || s.Mode != (0x8000 | (int)(binary ? Executable : Private))) throw Conflict();
        return s.Stamp;
    }

    static byte[] Shortcut(string executable, string icon, string role) {
        // Exec is first unescaped as a Desktop Entry string, then parsed as
        // quoted arguments. Neither the path nor the role goes through a shell.
        static string Escape(string value) => value.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("$", "\\$")
            .Replace("`", "\\`").Replace("%", "%%").Replace("\\", "\\\\");
        // GIO tests argv[0] for existence before expanding %% to %. The
        // Desktop Entry spec also excludes '=' from the program name. Pass
        // those directories as an argument to GNU env instead, without a shell.
        var launch = executable.Contains('%') || executable.Contains('=')
            ? $"/usr/bin/env -C \"{Escape(Path.GetDirectoryName(executable)!)}\" ./F5-DeviceOps --desktop"
            : $"\"{Escape(executable)}\" --desktop";
        return Encoding.UTF8.GetBytes($"""
            [Desktop Entry]
            Version=1.0
            Type=Application
            Name=F5 DeviceOps
            GenericName=F5 Server and Agent
            GenericName[ru]=Сервер F5 и агент
            Comment=Manage the club or connect this station
            Comment[ru]=Управление клубом и подключение рабочих станций
            Keywords=F5;DeviceOps;Server;Agent;Club;
            Keywords[ru]=F5;DeviceOps;Сервер F5;Агент F5;Клуб;Рабочие станции;
            Categories=System;
            Icon={icon.Replace("\\", "\\\\")}
            Exec={launch} {role}
            Terminal=false
            StartupNotify=false
            Actions=Choose;

            [Desktop Action Choose]
            Name=Choose mode
            Name[ru]=Выбрать режим
            Exec={launch} choose

            """);
    }

    internal static void Install(string role) {
        if (role is not ("server" or "agent" or "both" or "choose")) throw new ArgumentException(nameof(role));
        if (Environment.ProcessPath is not {} path || Path.GetFileName(path) == "dotnet")
            throw new InvalidOperationException("Для установки в меню запустите единый файл F5 для Linux.");
        Update(role);
    }
    internal static void Remove() => Update(null);

    // Memorise only exact file identities, never launch arguments, API keys or
    // registration data. The previous set permits recovery after a partial update.
    sealed record Files(string? Binary, string? Icon, string? Entry);
    sealed record Receipt(string Owner, string Release, string Source, Files Installed, Files Before);

    static void Update(string? role) {
        var data = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData,
            Environment.SpecialFolderOption.DoNotVerify);
        if (!Path.IsPathFullyQualified(data) || data.Any(char.IsControl)) throw Conflict();
        data = Path.GetFullPath(data);
        var parent = Path.Combine(data, "F5-DeviceOps");
        var app = Path.Combine(parent, "app");
        var applications = Path.Combine(data, "applications");
        if (role != null && Environment.GetEnvironmentVariable(F5.Shared.DeviceOpsDefaults.Variables.DataDir) is {} custom &&
            (!Path.IsPathFullyQualified(custom) || Path.TrimEndingDirectorySeparator(Path.GetFullPath(custom)) != Path.Combine(parent, "server")))
            throw new InvalidOperationException("Используется другой F5_DATA_DIR. Запускайте F5 с этим параметром из терминала.");
        if (!Folder(app, role != null, true)) return;
        using var guard = open(app, 0x80000 | 0x10000 | 0x20000); // O_CLOEXEC | O_DIRECTORY | O_NOFOLLOW
        if (guard.IsInvalid || flock(guard, 2 | 4) != 0) throw new IOException("Меню F5 уже обновляется.");
        bool hasMenu = Folder(applications, role != null);
        var binary = Path.Combine(app, "F5-DeviceOps");
        var icon = Path.Combine(app, "f5-deviceops.png");
        var entry = Path.Combine(applications, "f5-deviceops.desktop");
        var manifest = Path.Combine(app, ".menu-owner.json");
        var previous = CheckFile(manifest);
        Receipt? saved = null;
        if (previous != null) {
            if (new FileInfo(manifest).Length > 4096) throw Conflict();
            saved = JsonSerializer.Deserialize<Receipt>(File.ReadAllBytes(manifest));
            if (saved is not { Owner: Owner, Installed: not null, Before: not null }) throw Conflict();
        }
        var actual = new Files(CheckFile(binary, true), CheckFile(icon), hasMenu ? CheckFile(entry) : null);
        static bool Owned(string? file, string? installed, string? before) => file == null || file == installed || file == before;
        if (!Owned(actual.Binary, saved?.Installed.Binary, saved?.Before.Binary) ||
            !Owned(actual.Icon, saved?.Installed.Icon, saved?.Before.Icon) ||
            !Owned(actual.Entry, saved?.Installed.Entry, saved?.Before.Entry)) throw Conflict();
        if (role == null) {
            if (actual.Entry != null) File.Delete(entry);
            if (actual.Icon != null) File.Delete(icon);
            if (actual.Binary != null) File.Delete(binary);
            if (previous != null) File.Delete(manifest);
            return;
        }

        // Copy the currently running image, even if the Downloads path was
        // replaced. A normal menu launch never rereads the large binary.
        const string self = "/proc/self/exe";
        var source = (Inspect(self, true) ?? throw Conflict()).Stamp;
        if (saved != null && Version.Parse(saved.Release) > Version.Parse(ReleaseVersion.Current))
            throw new InvalidOperationException("В меню уже установлена более новая версия F5.");
        bool same = actual.Binary != null && (actual.Binary == source ||
            saved?.Installed.Binary == actual.Binary && saved.Source == source);
        var staged = new List<(string Temp, string Final, bool Replace)>();
        string Stage(string path, string? old, byte[]? content) {
            if (path != manifest && old != null && content != null && new FileInfo(path).Length == content.Length &&
                File.ReadAllBytes(path).AsSpan().SequenceEqual(content)) return old;
            var temp = Path.Combine(Path.GetDirectoryName(path)!, "." + Guid.NewGuid().ToString("N") + ".tmp");
            using (var output = new FileStream(temp, new FileStreamOptions {
                Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None,
                UnixCreateMode = content == null ? Executable : Private
            })) {
                staged.Add((temp, path, old != null));
                if (content == null) {
                    using var input = File.OpenRead(self);
                    input.CopyTo(output);
                } else output.Write(content);
                output.Flush(true);
            }
            return CheckFile(temp, content == null) ?? throw Conflict();
        }
        try {
            var next = new Files(same ? actual.Binary : Stage(binary, actual.Binary, null),
                Stage(icon, actual.Icon, IconBytes), Stage(entry, actual.Entry, Shortcut(binary, icon, role)));
            if (staged.Count == 0) return;
            var receipt = new Receipt(Owner, ReleaseVersion.Current, same ? saved!.Source : source, next, actual);
            Stage(manifest, previous, JsonSerializer.SerializeToUtf8Bytes(receipt));
            // Publish the receipt first and the launcher last. Every move stays
            // on its destination filesystem, including an XDG apps mount.
            File.Move(staged[^1].Temp, manifest, previous != null);
            foreach (var item in staged.SkipLast(1)) File.Move(item.Temp, item.Final, item.Replace);
        } finally {
            foreach (var item in staged) File.Delete(item.Temp);
        }
    }
}
#endif
