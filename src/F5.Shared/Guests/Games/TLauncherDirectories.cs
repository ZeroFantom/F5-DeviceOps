using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace F5.Shared;

/// <summary>Проверяет только два каталога текущего пользователя. Удерживает их от переименования до завершения операции.</summary>
public sealed class TLauncherDirectories : IDisposable
{
    /// <summary>Локальные настройки машины, доступные для записи только через администратора.</summary>
    public const string Policy = @"SOFTWARE\F5DeviceOps\TLauncher";
    const string Minecraft = ".minecraft", Launcher = ".tlauncher";
    static readonly StringComparer Same = StringComparer.OrdinalIgnoreCase;
    readonly Stack<SafeFileHandle> handles = new();

    /// <summary>Возвращает локальный путь для чтения. Неизвестные junction, символьные ссылки и вложенные перенаправления запрещены.</summary>
    public static string? Resolve(string roaming, string leaf)
    {
        try
        {
            using var pins = new TLauncherDirectories();
            return pins.Open(roaming, leaf);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or System.Security.SecurityException)
        {
            return null;
        }
    }

    /// <summary>Только явное решение администратора машины разрешает обновление пускателя при открытии.</summary>
    public static bool AutoUpdate
    {
        get
        {
            try { return ReadPolicy("AutoUpdate") is 1; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return false; }
        }
    }

    static object? ReadPolicy(string value)
    {
        if (!OperatingSystem.IsWindows()) return null;
        using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var key = machine.OpenSubKey(Policy, writable: false);
        return key?.GetValue(value, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
    }

    /// <summary>Удалённый запрос не задаёт путь. При отсутствии папки разрешает создать только .tlauncher обычного гостя.</summary>
    public string? Open(string roaming, string leaf, bool createLauncher = false)
    {
        if (!OperatingSystem.IsWindows() || leaf is not (Launcher or Minecraft) ||
            !Same.Equals(roaming, Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData)) ||
            !PinOrdinary(roaming)) throw new InvalidDataException("Недоступен локальный профиль Windows.");

        var source = Path.Combine(roaming, leaf);
        var attributes = Attributes(source);
        if (attributes == null)
        {
            if (!createLauncher || leaf != Launcher) return null;
            Directory.CreateDirectory(source);
            attributes = File.GetAttributes(source);
        }
        if (!attributes.Value.HasFlag(FileAttributes.Directory)) throw new InvalidDataException();
        if (!attributes.Value.HasFlag(FileAttributes.ReparsePoint))
        {
            Pin(source, false);
            return source;
        }

        // Do not query the destination until the exact local mount point is approved.
        var value = leaf == Launcher ? "LauncherDirectory" : "MinecraftDirectory";
        if (ReadPolicy(value) is not string destination || !AllowedDestination(destination))
            throw new InvalidDataException("Перенаправление не утверждено.");
        var handle = Pin(source, true);
        if (!Same.Equals(JunctionTarget(handle), @"\??\" + destination) || !PinOrdinary(destination))
            throw new InvalidDataException("Не подтверждён конечный путь перенаправления.");
        return destination;
    }

    static FileAttributes? Attributes(string path)
    {
        try { return File.GetAttributes(path); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    internal static bool AllowedDestination(string path) =>
        LauncherLocation.ClientPath(path + @"\TLauncher.exe") &&
        !path[3..].Split('\\').Any(part => new[] { "Users", "Documents and Settings", "AppData", "Windows",
            "WindowsApps", "Program Files", "Program Files (x86)", "ProgramData", "Recovery", "$Recycle.Bin",
            "System Volume Information" }.Contains(part, Same));

    /// <summary>Удерживает проверенный каталог EXE при подготовке и замене пускателя.</summary>
    public void PinClient(string file)
    {
        if (!LauncherLocation.ClientPath(file) || !Same.Equals(Path.GetFileName(file), "TLauncher.exe") ||
            Path.GetDirectoryName(file) is not { Length: > 3 } folder || !PinOrdinary(folder))
            throw new InvalidDataException("Путь к TLauncher не подтверждён.");
    }

    bool PinOrdinary(string path)
    {
        if (!LauncherLocation.ClientPath(path + @"\TLauncher.exe") ||
            !Same.Equals(Path.GetFullPath(path), path) || new DriveInfo(path[..3]).DriveType != DriveType.Fixed)
            return false;
        string parent = path[..3];
        foreach (var part in path[3..].Split('\\'))
        {
            parent = Path.Combine(parent, part);
            Pin(parent, false);
        }
        return true;
    }

    // Open each component itself, never a link target. No DELETE sharing while an operation is pending.
    SafeFileHandle Pin(string path, bool junction)
    {
        const uint directory = 0x02000000, noFollow = 0x00200000, openExisting = 3;
        var handle = OpenDirectory(path, 0, junction ? FileShare.Read : FileShare.ReadWrite, IntPtr.Zero,
            openExisting, directory | noFollow, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            int error = Marshal.GetLastWin32Error();
            handle.Dispose();
            if (error == 5) throw new UnauthorizedAccessException();
            throw new IOException("Не удалось зафиксировать каталог.");
        }
        handles.Push(handle);
        var attrs = File.GetAttributes(path);
        if (!attrs.HasFlag(FileAttributes.Directory) || attrs.HasFlag(FileAttributes.ReparsePoint) != junction)
            throw new InvalidDataException("Недопустимый каталог.");
        return handle;
    }

    static string? JunctionTarget(SafeFileHandle handle)
    {
        const uint fsctlGetReparsePoint = 0x000900A8;
        var buffer = new byte[16 * 1024];
        return DeviceIoControl(handle, fsctlGetReparsePoint, IntPtr.Zero, 0, buffer, buffer.Length,
            out var length, IntPtr.Zero) ? MountPoint(buffer.AsSpan(0, length)) : null;
    }

    // Read the substitute name from the Windows mount-point structure, never the friendly print name.
    internal static string? MountPoint(ReadOnlySpan<byte> data)
    {
        const uint mountPoint = 0xA0000003;
        if (data.Length < 16 || BinaryPrimitives.ReadUInt32LittleEndian(data) != mountPoint ||
            BinaryPrimitives.ReadUInt16LittleEndian(data[4..]) != data.Length - 8) return null;
        var start = 16 + BinaryPrimitives.ReadUInt16LittleEndian(data[8..]);
        var size = BinaryPrimitives.ReadUInt16LittleEndian(data[10..]);
        return size > 0 && start + size <= data.Length && (start | size) % 2 == 0
            ? Encoding.Unicode.GetString(data.Slice(start, size)) : null;
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    static extern SafeFileHandle OpenDirectory(string path, uint access, FileShare share, IntPtr security, uint mode, uint flags, IntPtr template);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    static extern bool DeviceIoControl(SafeFileHandle file, uint control, IntPtr input, int inputSize,
        [Out] byte[] buffer, int capacity, out int returned, IntPtr overlapped);

    /// <summary>Освобождает удерживаемые дескрипторы от дочерних папок к родительским.</summary>
    public void Dispose()
    {
        while (handles.TryPop(out var handle)) handle.Dispose();
    }
}
